# mecmon — development context (handoff)

Working notes for continuing development in VS Code. Everything here came out of the
reverse-engineering phase (2026-12-27 → 12-29). The `docs/` folder is the source of truth; this
file is the index and the "what you need to know before touching code" sheet.

## 0. TL;DR

- **Phase 1–5 done:** solution scaffold (`Mecmon.slnx`, `global.json`,
  `Directory.Build.props`, `Directory.Packages.props`), all `src/` + `tests/` projects,
  `packaging/`, `.github/workflows/{ci,release}.yml`, the NativeAOT spike gate (verified
  locally and CI green), the driver layer + `mec0003` driver with conformance tests,
  the transports (Windows HID, Linux usbfs, Fake), pacing decorator, device discovery +
  probe, sampler and `mecmonctl device probe` (Windows live read verified, Q1 only), the
  policy state machine with fake-clock tests, and the SQLite storage/retention/forecast
  layer with `mecmonctl history forecast`.
  Next task: **phase 6 — daemon host, config, logging, systemd/udev** (`docs/PLAN.md` §13).
- Scope: a rewrite of **UPSmart** (IDBK) for UPSes with the **MEC0003** USB bridge — Windows
  desktop app + headless Linux daemon + multi-host shutdown agent.
- Target: **.NET 11 (`net11.0`, SDK 11.0.101)**, Avalonia UI, **NativeAOT on Linux**, self-contained
  JIT on Windows, SQLite, HTTP API. Read `docs/PLAN.md` §0 for the locked decisions.
- Hardware in hand: **Kenika KE-600** (bridge `MEC0003`, USB `0001:0000`, firmware `V3.8`).

## 1. Repo

| | |
|---|---|
| remote | <https://github.com/gersur/mecmon> (public), branch `master` |
| local (this PC) | `C:\Users\ger_2\Project\mecmon` |
| licence | Apache-2.0 (`LICENSE`) + `NOTICE` (provenance/credits) |
| commit identity | `gersur <1871841+gersur@users.noreply.github.com>` (local git config; keep it — no real name) |
| first docs commit | `c64b48d` on top of GitHub's `d844377 "Initial commit"` |

```
README.md            quick intro, compatibility table, references/credits
LICENSE  NOTICE      Apache-2.0 + provenance + credit list
context.md           this file
.gitignore .gitattributes
docs/
  protocol.md           MEC0003 wire protocol — everything verified, with evidence (§3–§10)
  PLAN.md               implementation plan: decisions, layout, phases, retention maths, UI rules
  architecture.md       driver / transport / canonical-model design (multi-protocol ready)
  upsmart-features.md   the vendor app's full feature inventory (what we're re-implementing)
  compatibility.md      which UPSes/brands are in scope, how to check a new one
  shutdown-test.md      the verified output-off run (S03 → cut at T+3 min, clean shutdown)
  dotnet12-readiness.md .NET 12 avoid-list so the upgrade is a TFM bump only
```

## 2. Locked decisions (don't re-open without a reason)

- **Runtime** .NET 11 (`net11.0`), SDK 11.0.101. **AOT on Linux** (`linux-x64` + `linux-arm64`,
  Pi 3B+ floor = ARMv8.0-A); **Windows = self-contained JIT** (`win-x64`); browser head = Wasm.
  No .NET runtime installed on any target.
- **UI** Avalonia: one shared project (`Mecmon.Ui`), two heads — `Ui.Desktop` (Win + Linux) and
  `Ui.Browser` (net11.0-browser, wasm served by the API when `api.http.enabled`). Tray via built-in
  `TrayIcon`.
- **Architecture** driver-based: `IUpsDriver` + `IUpsDriverFactory` + `DriverRegistry` (compile-time
  list — no reflection, AOT-safe). **v1 registers only `mec0003`** (`docs/architecture.md`).
- **Storage** SQLite (`Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3`, `Batteries_V2.Init()`),
  samples capped at 50 MiB, `history.maxSizeMb ≤ 50`, forecast via `mecmonctl history forecast`.
- **API** Kestrel minimal API + JSON source-gen; unix socket `/run/mecmon.sock` on Linux; Windows
  tray hosts the core in-process; TCP listener only when `api.http.enabled` (default **off**);
  bearer token mandatory when listen is not loopback.
- **Agent** separate OS-agnostic binary `mecmon-agent`: first-claim pairing (Portainer-style) then
  certificate-pinned mTLS (SHA-256 fingerprints, no name validation, no TLS session resumption).
- **Names**: repo `mecmon`; binaries `mecmond`, `mecmonctl`, `mecmon-agent`; namespaces `Mecmon.*`;
  systemd `mecmon.service`, `mecmon-agent.service`; udev `99-mecmon.rules`;
  paths `%ProgramData%\mecmon\` / `/etc/mecmon/`, `/var/lib/mecmon/`.
- **Shutdown policy**: `onBatteryGraceSeconds=120`, `onBatteryLowSeconds=0`, `dryRun`,
  `shutdown.upsOutput = off | stayOff`, `shutdown.upsOutputDelayMinutes = 3`.
  No scheduler (manual command only), no SMS, no SNMP, no three-phase, no battery management.
- **Command ids**: UPSmart's own wording (`battery_test_10s`, `battery_low_voltage_test`,
  `switch_buzzer`, `cancel_test`, `cancel_shutdown`, `battery_test_minutes`, `shutdown_os_and_ups`);
  NUT names (`test.battery.start.quick`, `beeper.toggle`, `shutdown.stayoff`, …) are aliases.
- **UI copy must be model-neutral** — never "on this unit" / "not supported by this unit". Use the
  vendor's tip: "Some UPS models do not support these commands."

## 3. Verified protocol — the short version (details + evidence in `docs/protocol.md`)

**Transport.** Megatec **Q1** command strings tunnelled through **USB string descriptors**:
`bmRequestType 0x80, bRequest 6 (GET_DESCRIPTOR), wValue 0x0300|index, wIndex 0x0409, wLength 0x66`.
On Windows that means `HidD_GetIndexedString(h, index, buf, **100**)` — the HID stack adds 2, so
**BufferLength = 0x64 = 100** is the only value that refreshes; anything else returns a stale cache
(≤80 bytes → the transfer fails). HID report paths are dead (GET/SET feature timeout, no OUT
endpoint, input reports never arrive).

**Index table** (`index → serial command`):
`0x01` MEC0003 · `0x02` bridge status text · `0x03` Q1 · `0x0c` I (fw) · `0x0d` F (ratings) ·
`0x04` T · `0x05` TL · `0x0b` CT/C · `0x07` Q · `0x06` T<n> (length `0x64 + (n%10) + ((n/10)<<4)`) ·
output-off `S<mm>` on the **delay grid** (high nibble; low nibble `8` = stay-off, `0` = restore) ·
`0xf3` BL (**banned** — locks bridges).

**Delay grid** (verified `0x88` = 3 min; grid from GreenCell GCUPS via `gcups-rs`):
`0x18`=30 s · `0x28`=35 s · `0x38`=40 s · `0x48`=47 s · `0x58`=53 s · `0x68`=60 s · `0x78`=2 min ·
**`0x88`=3 min** · `0x98`=4 min · `0xA8`…`0xE8`=5…9 min. `0x58` is 53 s — **not** "immediate".

**Q1 reply** `(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000\r` →
in V, fault V, out V, load %, Hz, batt V, temp °C, 8 bits (left→right):
`utility_fail, battery_low, avr, fault, line_interactive, self_test, shutdown_active, beeper`.

**Rules that must be in the sampler/policy:**
- wire `wLength = 0x66` only (Windows `BufferLength = 100`); **≥ 500 ms** between requests,
  single-flight; never probe unknown indices; all-zero Q1 after power-up is discarded;
  one talker per device (the vendor app holds it exclusively on Windows → WinError 32 if running).
- **Self-test guard:** `T` sets `utility_fail` **and** `self_test` together → ignore `utility_fail`
  while `self_test` is set, or pressing *Battery Test 10 Seconds* starts the shutdown timer.
- **`shutdown_active` bit = acknowledgement** for an output-off command (went 1 within 1.4 s after
  `0x88`).
- **No cancel:** `CT` (`0x0b`) does nothing on the KE-600 — a sent `S…` cannot be recalled.
  Verified: `T` works, `Q` and `CT` have no effect on this unit (`Switch Buzzer`/`Cancel…` stay
  enabled in the UI with the vendor tip).
- Lock-up recovery: try software USB reset (`usbreset` → sysfs `authorized` cycle → xHCI rebind,
  as `nobreak-omarchy` does) before a physical replug.
- Known chip quirk: Q1's 2nd byte can arrive as the descriptor type (`0x03`/`0x04`) — validate.

**Measured on this PC** (134 shutdowns over 120 days): median shutdown **12 s**, p90 21 s, worst
**126 s**, zero unclean → `upsOutputDelayMinutes = 3` (`0x88`). Grid is the only delay mechanism —
the UPS has no "cut when load drops" command.

**Vendor logs** (UPSmart): `…\AppData\Local\VirtualStore\Program Files (x86)\IDBK\UPSmart\`
`analogLogdb\SphUPSAnalogYYYYMMDD.db` (one file/day, 30 s rows) and `alarmLogdb\SphUPSAlarmYYYYMM.db`
(event ids: 11/10 = AVR buck on/off, 14/15 = mains loss, **73 = app start**).

## 4. Open / unverified (do not treat as settled)

1. **usbfs on Linux** — control transfer while `usbhid` stays bound: reported working (mec0003-ups,
   Debian 13); Windows HID live read verified in phase 3, **usbfs still not tested on the Pi**.
2. **`T<n>` (0x06) for n ≥ 10** — encoding is UPSmart's formula (`0x64 + (n%10) + ((n/10)<<4)`);
   identical to NUT's `0x64+n` for n ≤ 9. Device decode for n ≥ 10 unobserved → UI warns ≥ 10 min.
3. **Mains-cycle auto-restart** — after output-off *and* mains removed, does the output come back
   by itself when mains returns? Expected yes (vendor "Auto restart"); confirm after a nightly run.
   The `restore` command form (`S<mm>R<rrrr>`, `0x_0` grid) is **not implemented / not needed**.
4. **Wake-up `0x0a`** — claimed by `gcups-rs` (CLI `wakeup`); untested. `I` (`0x0c`) returns a model
   string (`# 2000VA`) on GreenCell vs firmware (`# V3.8`) here.

## 5. Next step — phase 6 (start here in VS Code)

Phase 5 gate passed locally: `HistoryStore` (schema `samples` WITHOUT ROWID, `events`,
`meta`; scaled integer measurements; WAL, `synchronous=NORMAL`, incremental auto-vacuum),
`HistoryWriter` (batched samples/events every `batchCommitSeconds`, flush on dispose,
enabled flag), `HistoryForecast`/`HistoryOptions` (29.3 bytes/row conservative budget;
retention clamped to capacity) and `HistoryStore.EnforceRetentionAsync` (age + size-cap
pruning with incremental vacuum). `mecmonctl history forecast` works with and without
`--db`. `docs/retention.md` records the schema/scaling/formula; a 200k-row calibration
measured 28.2 bytes/row on this PC, so the forecast keeps 29.3.

Phase 4 gate passed locally: `ShutdownPolicy` (Core) with `ShutdownPolicyOptions`
(`onBatteryGraceSeconds=120`, `onBatteryLowSeconds=0`, `dryRun`, `upsOutput=off|stayOff`,
`upsOutputDelayMinutes=3`), `PolicyState` (`OnMains`/`OnBattery`/`ShuttingDown`),
`PolicyEvent`/`PolicyAction`/`PolicyUpdate` and fake-clock tests. `Observe` consumes fresh
snapshots (stale samples are ignored; deadlines still expire via `Tick`/`Observe`), the
self-test guard suppresses `utility_fail`/`battery_low` while `SelfTest` is set, battery-low
timer picks the earlier deadline, `CommitShutdown` emits ordered `UpsOutputOff` (`S` delay)
then `OsShutdown` actions; mains restore before commit cancels, `dryRun` emits no actions.

Phase 3 gate passed locally: Windows HID (`hid.dll`) / Linux usbfs (`ioctl`) / Fake
transports, `PacedTransport` (≥ 500 ms, single-flight, `TimeProvider`), `DeviceDiscovery`
(enumerate → match → paced probe → create), `UpsSampler` (failed poll ⇒ stale, never
synthesized) and `mecmonctl device probe`; Windows live read verified (236 V in / 235 V out,
53 %, 49.8 Hz, 13.6 V batt, 29 °C, firmware V3.8, Q1 only — UPSmart stopped first).
Linux tests and CLI NativeAOT publish verified in WSL; Linux usbfs on the Pi still to test
on real hardware. Next: phase 6 daemon host, config, logging, systemd/udev.

Phase 1 gate passed locally: Linux/WSL `dotnet build -warnaserror` (0 warnings),
`dotnet test`, `dotnet format --verify-no-changes`, and `dotnet publish -r linux-x64
-p:PublishAot=true` for `mecmond` + `Ui.Desktop` all succeed with no IL2xxx/IL3xxx;
the published `mecmond` runs (SQLite sample + `/health`), the UI launches under Xvfb.
Linux arm64 cross-publish verified for `mecmond` with
`-p:ObjCopyName=aarch64-linux-gnu-objcopy`. CI workflows are committed and green on
GitHub Actions.

Commands (SDK 11.0.101 pinned by `global.json`):

```bash
dotnet build Mecmon.slnx -warnaserror
dotnet test Mecmon.slnx
dotnet format Mecmon.slnx --verify-no-changes
dotnet publish src/Mecmon.Daemon -c Release -r linux-x64 -p:PublishAot=true   # needs clang on Linux
```

WSL Debian setup on this PC: SDK 11.0.101 in `/home/builduser/.dotnet` (not on default
PATH), `clang`, `zlib1g-dev`, `libicu76`, `xvfb` + X11 libs, `gcc-aarch64-linux-gnu` +
`binutils-aarch64-linux-gnu`. Publish from `/mnt/c/...` with `--artifacts-path` or expect
shared `bin/obj` churn.

Phase 1 placeholders to replace in later phases: `Mecmon.Api/SpikeApi.cs`,
`Mecmon.Daemon/Program.cs`, Agent `Program.cs`, UI hello views, the systemd/udev drafts.
Packages pinned in `Directory.Packages.props`: Avalonia 12.2.2, Microsoft.Data.Sqlite
11.0.1, SQLitePCLRaw.bundle_e_sqlite3 3.0.5, xunit 2.9.3. Known traps handled: minimal
API needs `<EnableRequestDelegateGenerator>true</EnableRequestDelegateGenerator>`
(IL2026/IL3050 otherwise); UI projects pin `UseOptimizedPublish=false`; no
`BeforeBuild`/`AfterBuild` hooks; `IsAotCompatible` on every lib besides tests.
`Mecmon.Ui.Browser` builds and publishes as a plain net11.0-browser assembly; a real
Wasm `wwwroot` bundle needs the `wasm-tools` workload (release.yml installs it — verify
in phase 9).

## 6. Dev environment on the Windows box (state at handoff)

- **.NET SDKs**: 10.0.204 and 11.0.101 (`dotnet --list-sdks`). Runtimes incl. Desktop.
- git 2.56.1; Git Credential Manager 2.9.1 has a stored token for `github.com` (user `gersur`)
  → push works. `gh` CLI is **not** installed.
- Node v26.8.1 · rustc · WSL2 Debian (stopped) · no Go · no MSVC `cl`.
- Python: `python` = Hermes venv 3.11 (no pip); `py -3` = 3.14.6 with `capstone`, `pefile`.
- Vendor app: `C:\Program Files (x86)\IDBK\UPSmart\UPSmart.exe` (auto-starts via HKCU Run, `-min`).
  **Stop it before touching the device** (it holds the HID handle exclusively):
  `Get-Process UPSmart -EA SilentlyContinue | Stop-Process -Force` — restart with
  `Start-Process 'C:\Program Files (x86)\IDBK\UPSmart\UPSmart.exe'`.
  Settings: `C:\ProgramData\UPSmart\db\`; logs: the VirtualStore path above; EULA in `License\`.
- Device instance path is not stable — enumerate by `VID_0001&PID_0000` and open the interface
  `\\?\hid#vid_0001&pid_0000#<instance>#{4d1e55b2-f16f-11cf-88cb-001111000030}`.
- Older Python PoC (outside this repo): `C:\Users\ger_2\Project\ups-monitor\ups_status.py`
  (raw `HidD_GetIndexedString` Q1 reader — **note:** it uses a 512-byte buffer, which is the stale
  cache bug; the correct buffer is 100 on Windows).
- The probe scripts from the RE sessions lived in the Hermes scratch dir
  (`…\hermes\cache\scratch\exp_cmd.py`, `exp_shutdown_pc.py`, …) and may be gone — re-create from
  `docs/protocol.md` when the transport is written.

**Safety when re-running hardware experiments:** `S…` **cuts the UPS outlet** (everything on it);
`CT` does not cancel; `0x58` is 53 s not "now"; never probe indices outside the table; stop
UPSmart first; keep ≥ 500 ms between requests.

## 7. Conventions & guardrails

- **Licence/credit**: Apache-2.0; `NOTICE` carries the provenance/credits. Don't paste vendor code,
  binaries or assets (UPSmart.exe, `.qm`, icons, CHM, string dumps). Docs may cite facts and short
  labels. No competitor wording in UI copy.
- **.NET 12 avoid-list** — see `docs/dotnet12-readiness.md`: no `BeforeBuild`/`AfterBuild`
  hooks, no `NativeLibrary.Load("")`, no `Reflection.Emit`, no `rollForwardOnNoCandidateFx`,
  no COM/VARIANT interop, no Base64 fingerprints (hex), UI projects pin `<UseOptimizedPublish>false`.
- **Naming**: `Mecmon.*` namespaces; `mecmond` / `mecmonctl` / `mecmon-agent`; `Ui` targets
  `net11.0` and `net11.0-browser`.
- **Do not** add: scheduler, SMS modem, SNMP, three-phase, battery management, NUT-protocol server,
  dynamic plugin loading (see `docs/architecture.md` §10 for "deliberately not in v1").
- Adding a protocol later = new `Mecmon.Drivers.<Name>` project + one line in
  `DriverRegistry.Default` + conformance tests — never touch sampler/policy/storage/API/UI.

## 8. References (what each source gave — full list in README / `docs/compatibility.md`)

- **NUT** (`nutdrv_qx`, `ebkpro`/`hunnox`/`krauler` subdrivers, GPL-2.0-or-later) — command index table,
  compat facts.
- **jeroentrappers/mec0003-ups** (MIT) — the `wLength 0x66` rule, usbhid coexistence, single-talker,
  NUT `LD_PRELOAD` pace/length shim.
- **zommiommy/gcups-rs** (Apache-2.0) — delay grid, restore nibble, wake-up `0x0a` claim.
- **carl0sfelipe/nobreak-omarchy** (MIT) — software USB reset ("autoheal").
- **VTFLAB/nut-krauler-mec0003-fix** — Q1 2nd-byte corruption note.
- **Kri-stof/energenie-ups-linux** (MIT) — independent `0x66` confirmation.
- **AlessioSavelli/greencell-ups-monitor** (MIT) — GreenCell compatibility.
- Vendor: **UPSmart** (Guangdong IDBK Software Technology Co., Ltd) — interoperability target only.

## 9. Timeline (for orientation)

2026-12-27/28 — RE sessions: UPSmart binary analysed (Ghidra), device probed on Windows; read-length
rule found (100 bytes), command channel verified (`T` works, `Q`/`CT` no-op), self-test guard
discovered, `S03` output-off verified end-to-end (cut at T+3 min, clean shutdown); docs written.
2026-12-28 — docs reviewed/corrected; compatibility + README; Apache-2.0 + NOTICE.
2026-12-29 — repo renamed `mecmon`, binaries `mecmond`/`mecmonctl`, `docs/architecture.md` (driver
layer), git initialised, first push; this handoff file.
