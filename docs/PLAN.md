# mecmon — implementation plan

Status: planning. Scope: rewrite of UPSmart (IDBK) for the MEC0003 USB bridge, Windows + Linux.

## 0. Locked decisions

| Area | Decision |
|---|---|
| Runtime | .NET 11 (`net11.0`), SDK 11.0.101. STS, released 2026-11-10, EOL 2028-11-14 — same date as .NET 10 LTS |
| Binary policy | **North star: NativeAOT on Linux** — `mecmond`, `mecmonctl`, `agent` and `Ui.Desktop` ship `PublishAot=true` for `linux-x64` / `linux-arm64`. Windows ships **self-contained JIT** (`win-x64`); AOT there is optional, best-effort only. The browser head is WebAssembly. No .NET runtime install on any target. |
| UI | **Avalonia** — one shared XAML project (`Ui`), compiled twice: `Ui.Desktop` (net11.0; ships for **Windows and Linux desktop** — Win32 / X11-Wayland backends) and `Ui.Browser` (net11.0-browser, WebAssembly, served by the HTTP server when `api.http.enabled`; this is the UI on headless Linux) |
| Windows tray | Avalonia built-in `TrayIcon` control (`NativeMenu`, `.ico`) |
| Linux | daemon headless by default (systemd, NativeAOT, no runtime installed); optional desktop UI and browser head |
| Linux targets | `linux-x64`, `linux-arm64` (Raspberry Pi 3B+ / Cortex-A53 = ARMv8.0-A, the AOT baseline) |
| Protocols | **driver-based** — `IUpsDriver` + `DriverRegistry` (compile-time list, AOT-safe); v1 registers **only `mec0003`**, a second protocol is a new driver project + one registry line (`docs/architecture.md`) |
| Device | MEC0003 bridge, USB `0001:0000`, Megatec Q1 over USB string descriptors |
| Config | JSON, `System.Text.Json` source-generated |
| Storage | SQLite (`Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3`) |
| API | HTTP/JSON minimal API (Kestrel). Linux: always on a unix socket (`/run/mecmon.sock`). Windows: the tray app hosts the core in-process; the TCP listener exists **only** when `api.http.enabled` (default off; loopback unless configured otherwise) |
| Agent | separate OS-agnostic binary, first-claim pairing then certificate-pinned mTLS |
| Builds | GitHub Actions |
| Container | none (native packaging) |

## 1. Solution layout

```
mecmon/
├─ Mecmon.slnx
├─ global.json                      pin SDK 11.0.1xx, rollForward latestFeature
├─ Directory.Build.props            net11.0, Nullable, AotCompat defaults, analyzers
├─ Directory.Packages.props         central package versions
├─ src/
│  ├─ Mecmon.Core/           canonical model, driver/transport contracts, sampler, policy, config, events
│  ├─ Mecmon.Drivers/        composition root: DriverRegistry.Default (one line per driver)
│  ├─ Mecmon.Transport/      device enumeration + transports: Windows HID, Linux usbfs, serial, Fake
│  ├─ Mecmon.Drivers.Mec0003/  the MEC0003 driver — Q1 parser, command table, delay grid, pacing
│  ├─ Mecmon.Storage/        SQLite schema, writer, retention, forecast
│  ├─ Mecmon.Platform/       platform seams + per-OS implementations (see §2)
│  ├─ Mecmon.Api/            Kestrel minimal API, JSON source-gen, SSE
│  ├─ Mecmon.Notify/         SMTP (MailKit); desktop notifications live in the UI heads
│  ├─ Mecmon.Daemon/         headless host (Linux, also Windows console)
│  ├─ Mecmon.Cli/            mecmonctl
│  ├─ Mecmon.Agent/          OS-agnostic shutdown agent
│  └─ ui/
│     ├─ Mecmon.Ui/          shared Avalonia AXAML views + view models + IUpsClient
│     ├─ Mecmon.Ui.Desktop/  net11.0 — native window, Windows + Linux (one project)
│     └─ Mecmon.Ui.Browser/  net11.0-browser — wasm static site, served by the API
├─ tests/
│  ├─ Mecmon.Core.Tests/     parser, state machine, sampler pacing (fake clock)
│  ├─ Mecmon.Driver.Tests/   driver conformance suite (same cases for every protocol)
│  └─ Mecmon.Storage.Tests/  retention, forecast, size calibration
├─ packaging/
│  ├─ systemd/mecmon.service
│  ├─ systemd/mecmon-agent.service
│  ├─ udev/99-mecmon.rules
│  └─ windows/  (no installer in v1: zip + optional Task Scheduler entry)
├─ docs/
│  ├─ protocol.md  upsmart-features.md  compatibility.md
│  ├─ architecture.md  config.md  api.md  agent.md  retention.md
│  ├─ dotnet12-readiness.md  build.md
└─ .github/workflows/  ci.yml  release.yml
```

## 2. Platform seams — keep the Windows/Linux diff tiny

One codebase. Everything below Core/Storage/Api/Notify is shared. Exactly four seams differ,
each a one-file implementation behind an interface, chosen by `OperatingSystem.IsWindows()`:

| Seam | Windows | Linux |
|---|---|---|
| `IHidTransport` (used by drivers) | `hid.dll` P/Invoke (`SetupDi*`, `HidD_GetIndexedString`) | libc `ioctl(USBDEVFS_CONTROL)` on `/dev/bus/usb` (no libusb, no cgo) |
| `ISystemPower` | `shutdown.exe /s /t N`, cancel `shutdown.exe /a` | `systemctl poweroff` (fallback `shutdown -h now`) |
| `IUserNotifier` | desktop head: Avalonia `TrayIcon` balloon (no WinRT/COM → AOT-safe); daemon only logs | desktop head: `TrayIcon` / libnotify; daemon only logs |
| `IPaths` | `%ProgramData%\mecmon\` | `/etc/mecmon/`, `/var/lib/mecmon/`, `/run/mecmon.sock` |

Sampler, policy, storage, API, CLI, agent protocol: **identical** on both. A `FakeTransport`
lets the whole daemon run on any OS for tests and demos.

Above the transports sits the **protocol seam**: every UPS protocol is an `IUpsDriver` registered in
`DriverRegistry.Default` (`docs/architecture.md`). v1 registers only `mec0003`; adding RS232-Q1, a
USB-HID report protocol or SNMP means a new driver project and one registry line — the sampler,
policy, storage, API and UI never learn a protocol detail.

## 3. Protocol + sampler rules (full spec in docs/protocol.md)

- Command = string-descriptor index. `Q1` = `0x03`; `I` `0x0c`; `F` `0x0d`; `T` `0x04`; `TL` `0x05`;
  `CT` `0x0b`; `Q` `0x07`; `T<n>` `0x06` with length `0x64 + (n%10) + ((n/10)<<4)`; output-off
  `S<mm>` on the **delay grid** in the index high nibble (`0x18` = 30 s, `0x28` = 35 s, `0x38` =
  40 s, `0x48` = 47 s, `0x58` = 53 s, `0x68` = 60 s, `0x78` = 2 min, **`0x88` = 3 min**, `0x98` =
  4 min … `0xE8` = 9 min — protocol.md §4); `BL` `0xf3` (banned — locks some bridges).
  The restore form (`0x_0` grid) is not implemented.
- Reads need wire `wLength = 0x66`, which on Windows means **`BufferLength = 0x64` (100)** passed to
  `HidD_GetIndexedString` (the HID stack adds 2). ≥ 500 ms between requests, single-flight, never
  probe unknown indices.
- Q1: `(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000` → in/fault/out V, load %, Hz, batt V,
  temp °C, 8 bits (on battery, battery low, AVR, fault, line-interactive, self-test, shutdown, beeper).
- Sampler: one background loop, 1 sample per `sampleIntervalSeconds` (default 2, min 1); failed
  poll ⇒ sample marked stale, **never** synthesised; all-zero Q1 after power-up is discarded.

## 4. Policy state machine (pure logic, fake-clock tested)

```
OnMains --utility_fail--> OnBattery(timer = onBatteryGraceSeconds)
OnBattery --utility_fail cleared--> OnMains            (cancel; log outage duration)
OnBattery --timer expires / battery_low--> ShuttingDown
OnBattery --battery_low (onBatteryLowSeconds = 0)--> ShuttingDown
ShuttingDown --mains restored--> OnMains (cancel before the OS shutdown is issued)
ShuttingDown --> issue OS shutdown (+ optional UPS output-off with upsOutputDelayMinutes)
```

**Self-test guard (mandatory):** a running self-test sets `utility fail` *and* `self-test`
(measured, protocol.md §5), so `utility_fail` is only a mains failure when `self_test` is clear.
Without this guard, pressing *Battery Test 10 Seconds* would start the shutdown countdown.
**No cancel path:** `CT` (`0x0b`) does nothing on this unit, so the UPS output-off command is
sent only once the shutdown is committed, and the OS countdown is what gets aborted on restore.

**`stayOff` verified 2026-12-28** (`docs/shutdown-test.md`): `0x88` (3 min on the delay grid)
with length `0x66`; the UPS sets the `shutdown active` bit within ~1 s and cut the output exactly
at T+3 min, with a clean OS shutdown and a 2 min margin. It stays off until the UPS button is
pressed — but only while mains is present. The `restore` command (`S<mm>R<rrrr>`) is **not
implemented**: after a mains cycle the unit is expected to auto-restart its output by itself, which
covers the nightly flow. Confirm that after the first nightly run and note it in the docs.

Emits `power_lost`, `power_restored`, `battery_low`, `shutdown_scheduled`, `shutdown_cancelled`,
`shutdown_started`, `ups_fault`, `self_test_started/finished`.

## 5. Storage & retention (formula + measurements in docs/retention.md)

Schema: `samples(ts INTEGER PRIMARY KEY, in_v, fault_v, out_v, load, freq, batt, temp, flags)
WITHOUT ROWID` — all values scaled integers; `events(id, ts, kind, detail)`;
`meta(k, v)`. `PRAGMA journal_mode=WAL`, `synchronous=NORMAL`, `auto_vacuum=INCREMENTAL`,
commits batched every `history.batchCommitSeconds` (default 30).

**AOT note:** `Microsoft.Data.Sqlite` needs its native `e_sqlite3` beside the exe
(`SQLitePCLRaw.bundle_e_sqlite3` + `SQLitePCL.Batteries_V2.Init()`). There is a known NativeAOT
gap (efcore#36068) — the phase-1 spike must prove insert/select under `PublishAot`.

**Measured** (200 000 rows, VACUUM'd): **29.3 bytes/row**.

| interval | rows/day | data/day | max days @ 50 MiB |
|---:|---:|---:|---:|
| 1 s | 86 400 | 2.53 MB | **20.7** |
| **2 s (default)** | 43 200 | 1.27 MB | **41.4** |
| 5 s | 17 280 | 0.51 MB | **103** |
| 10 s | 8 640 | 0.25 MB | **207** |

Config: `history.maxSizeMb` (1..50 — values > 50 rejected at validation), `history.retentionDays`
(clamped to the computed maximum, warning logged), `history.enabled`.
Enforcement at every commit: prune oldest rows while size > cap or age > retention, then
`PRAGMA incremental_vacuum`. `GET /api/v1/history/stats` and `mecmonctl history forecast`
return: configured interval, bytes/row, max days, effective retention, current size, oldest row.

**SSD wear**: 1.27 MB/day of rows; with WAL + 30 s batching the actual write volume is
≈ 50 MB/day (≈ 18 GB/year, worst case ~40 GB/year). That is far below any SSD's endurance
(hundreds of TBW) and even cheap SD cards — negligible. Options if it ever matters: batch at
60 s, `synchronous=OFF`, or a 5 s sample interval (5× less).

## 6. Config (docs/config.md has the full reference)

`device.*` (transport auto|usb|serial|fake, ids, serial port, sample interval) ·
`shutdown.{onBatteryGraceSeconds=120, onBatteryLowSeconds=0, dryRun, upsOutput=off|stayOff, upsOutputDelayMinutes=3}` ·
`history.{enabled, maxSizeMb=50, retentionDays, batchCommitSeconds}` ·
`api.http.{enabled=false, listen="127.0.0.1:8080"}` · `api.unixSocket` · `api.token` ·
`notify.{desktop, smtp{...}, webhook?, events[]}` · `agent.{enabled, listen="0.0.0.0:9443"}` ·
`log.level`. Hot reload on file change.

`upsOutput` sends `S<delay>` **before** the OS shutdown starts (our daemon dies with the OS, so
it cannot wait for the PC to be off; the UPS has no "cut when load drops" command — load is only
a measurement, and the only load event in the protocol is *Over Load Shutdown*). `stayOff`
(`((min<<4)+0x58)&0xFF`) needs the UPS button while mains is present; after a mains cycle the unit
is expected to bring its output back by itself. The delay comes from a **fixed grid** (30 s … 9 min);
the default `0x88` = 3 min is 1.4x the worst shutdown ever measured on this PC (126 s, see
protocol.md §4) and ~15x the median (12 s).
There is **no scheduler** — the same action is a manual command (`mecmonctl shutdown --ups`, API id
`shutdown_os_and_ups`, UI button).

## 7. HTTP API (docs/api.md)

`GET /api/v1/status` · `GET /api/v1/events` (SSE) · `GET /api/v1/history?from=&to=&step=` ·
`GET /api/v1/history/stats` · `GET|PUT /api/v1/config` · `POST /api/v1/commands` ·
`GET /api/v1/agents`, `POST /api/v1/agents` (pair), `DELETE /api/v1/agents/{id}`.

Command ids use **UPSmart's own wording** (its *Control* dialog), so the UI, CLI and docs speak the
same language the vendor's users already know:

| command id | label (exactly as UPSmart shows it) | protocol index |
|---|---|---|
| `battery_test_10s` | Battery Test 10 Seconds | `0x04` |
| `battery_low_voltage_test` | Battery Low Voltage Test | `0x05` |
| `switch_buzzer` | Switch Buzzer | `0x07` |
| `cancel_test` | Cancel Test | `0x0b` |
| `cancel_shutdown` | Cancel Shutdown | `0x0b` (same index) |
| `battery_test_minutes` (+ `minutes` 1–99) | Battery Test N Minute(s) | `0x06` |
| `shutdown_os_and_ups` | Shutdown OS and UPS | `S<mm>` **first** (`((min<<4)+0x58)&0xFF`), then the OS shutdown |

**UI warnings attached to commands** (shown next to the control, not hidden in docs). **The copy
stays model-neutral** — everything was verified on a Kenika KE-600, but the app ships for other
MEC0003 units too, so the UI never says "not supported by this unit":

- *Battery Test N Minute(s)* — from **10 minutes upward**: "Not recommended — tests of 10 minutes
  or more may not run for the expected duration." 1–9 minutes: no warning.
- Every battery test — "A battery test may not be cancellable and can run to completion."
- *Switch Buzzer*, *Cancel Test*, *Cancel Shutdown* — **enabled**, carrying the vendor's own tip:
  "Some UPS models do not support these commands." (No effect on the KE-600 — see protocol.md —
  but other models may support them, so they are never disabled.)
- *Shutdown OS and UPS* — "The UPS output turns back on when you press the UPS button **or** when
  mains power returns."

JSON via source-generated `JsonSerializerContext`. Optional bearer token — **mandatory** whenever
`api.http.listen` is not loopback. HTTP listener off by
default; enabling it is a checkbox in the Windows UI and a config key on Linux.

## 8. UI — Avalonia, one codebase, three targets

Shared project holds views (`.axaml`), view models and `IUpsClient` — desktop head implements it
in-process, browser head over HTTP to the same API. No platform calls in the shared project.

- `Ui.Desktop` (`net11.0`, one project, per-RID publish): Win32 backend on Windows, X11/Wayland
  on Linux. Tray via built-in `TrayIcon` (`.ico`, `NativeMenu`); on Linux it needs a
  StatusNotifierItem/AppIndicator host. Tray colour = state, balloon on transition.
  **Linux desktop costs no extra code** — same project, just a `linux-x64` / `linux-arm64`
  self-contained publish. On Linux the window is a client of the running systemd daemon (unix
  socket); on Windows the tray app embeds the host.
- `Ui.Browser` (`net11.0-browser`, Avalonia.Browser): same XAML → WebAssembly, published to a
  static `wwwroot`. When `api.http.enabled`, the daemon serves it from the same origin as the API
  (no CORS, no server-side .NET). No tray there — in-page state instead. This is the UI for a
  headless Linux box (opened from another machine's browser).

Main window: live readings + the 8 flags as chips, outage countdown banner, history chart, event
log, settings (timers, SMTP, HTTP toggle, agent pairing), test buttons. Windows autostart via
HKCU Run. All strings localisable.

## 9. Agent (docs/agent.md)

Separate binary, OS-agnostic, no UPS access. First run: no pairing → listens on 9443 with a
self-signed P-256 certificate. **Portainer-style**: the new (unpaired) agent accepts the first
claim; the master (`mecmonctl agents add <host>` / UI) connects, both sides pin each other's
certificate fingerprint (`master_fp`, `agent_fp` stored under `%ProgramData%` / `/var/lib`).
After pairing the agent rejects every other client at TLS (mTLS with the pinned cert). Local
`mecmon-agent reset` clears the pairing (root/admin only). Master→agent: HTTPS/JSON
`shutdown{dueAt,reason}` / `cancel` / `status`. Agent keeps its own countdown and can cancel.

## 10. AOT on Linux — the rules apply to all code

**Policy: every Linux executable ships NativeAOT** (`PublishAot=true`): `mecmond`, `mecmonctl`,
`mecmon-agent`, and `Ui.Desktop` for `linux-x64` / `linux-arm64`. **Windows ships
self-contained JIT** (`win-x64`) — AOT is optional there (if it builds clean we can switch it on).
The browser head is WebAssembly (`wasm-tools`). No .NET runtime is installed on any target either
way.

The rules below still apply to **every** project — the code is shared, and one AOT-unsafe
refactor breaks the Linux build. Enforced in CI from phase 1:

- `<IsAotCompatible>true</IsAotCompatible>` on every library; `<PublishAot>true</PublishAot>` set on
  the Linux publish targets; **any IL2xxx/IL3xxx or `RequiresDynamicCode` warning fails the build**.
- No reflection: no `Type.GetType` by string, no `Reflection.Emit`, no runtime `MakeGenericType`,
  compile-time DI registrations only.
- `System.Text.Json` source-generated `JsonSerializerContext` for every serialised type (API DTOs,
  config, agent messages). **No `Microsoft.Extensions.Configuration` binding** (reflection) — read
  the config JSON directly through the context.
- P/Invoke via `LibraryImport`, blittable signatures only (no COM, no VARIANT).
- Hand-rolled `sd_notify` (unix datagram, ~15 lines) instead of `Microsoft.Extensions.Hosting.Systemd`.
- Avalonia: `x:CompileBindings="True"` + `x:DataType` on every view; no runtime XAML loading;
  static resources where possible; `TrimmerRoots.xml` only for genuinely dynamic controls.
  **Set `<UseOptimizedPublish>false</UseOptimizedPublish>` on the UI projects.** History: the
  "optimized" AOT publish (which skips `Build`) was default-on in .NET 11 RC2, became opt-in in
  .NET 11 GA, and is default-on again in .NET 12. When it is on, Avalonia's `!AvaloniaResources`
  item is dropped and the AOT app dies at startup with “No precompiled XAML found” (Avalonia
  #22465, sdk #56645). Pinning it off is harmless today and required on .NET 12; re-test when
  Avalonia adapts.
- `Microsoft.Data.Sqlite`: `e_sqlite3` beside the exe (`SQLitePCLRaw.bundle_e_sqlite3`,
  `Batteries_V2.Init()`); the NativeAOT gap (efcore #36068) is a phase-1 spike gate.
- Prefer BCL over NuGet; measure published size per RID on CI (size regression = review).
- **Fallback (not silent):** if a spike proves a binary can't be AOT'd, that one binary becomes
  self-contained JIT and it is written down here.

## 11. GitHub Actions

- `ci.yml`: build + test on ubuntu-latest and windows-latest; **AOT publish of every Linux exe** —
  linux-x64 / linux-arm64 (clang + `gcc-aarch64-linux-gnu`, documented cross-compile path) — plus a
  self-contained `win-x64` build of `Ui.Desktop`; `TreatWarningsAsErrors` with IL2xxx/IL3xxx as
  errors; smoke-run the published binaries; record their sizes; upload artifacts;
  `dotnet format --verify-no-changes`.
- `release.yml`: tag-driven; artifacts — AOT `mecmond`/`mecmonctl`/`agent` for `linux-x64` + `linux-arm64`;
  AOT `Ui.Desktop` for `linux-x64`, `linux-arm64` and self-contained `Ui.Desktop` for `win-x64`;
  the `wwwroot` browser bundle; checksums.
- A `net12.0` probe job (manual dispatch) once the SDK is available.

## 12. Docs

`protocol.md` (reverse-engineering result, evidence, quirks) · `compatibility.md` (brands/models,
transports, why three-phase + SNMP are out of scope) · `upsmart-features.md` (inventory extracted
from the vendor binary, and what we implement) · `retention.md` (measurements + formula) ·
`agent.md` · `api.md` · `config.md` · `architecture.md` · `build.md` · `dotnet12-readiness.md` ·
`README.md` (screenshots, quickstart, compatibility table).

## 13. Phases

| # | Deliverable | Done when |
|---|---|---|
| 0 | docs: protocol, features, compatibility, this plan | files written |
| 1 | solution scaffold + CI skeleton + **AOT spike gate** (Kestrel + SQLite + Avalonia hello, `PublishAot`) | `dotnet build` green on both OSes; AOT publish of the spike on **linux-x64** has **zero** IL2xxx/IL3xxx warnings and runs |
| 2 | Driver layer (`IUpsDriver` / `DriverRegistry` / canonical model) + the **mec0003** driver (Q1 parser, status bits, command table) | driver conformance tests from real captures pass |
| 3 | Transports: Windows HID, Linux usbfs, Fake; pacing decorator; device enumeration + probe; sampler | live read on this PC; Linux read over SSH on the Pi (floor is Pi 3B+) |
| 4 | Policy state machine | fake-clock tests cover all transitions |
| 5 | Storage + retention + forecast | measured numbers reproduced; `mecmonctl history forecast` works |
| 6 | Daemon host, config, logging, systemd/udev | `systemctl start mecmon` on Pi |
| 7 | API + `mecmonctl` | endpoints tested with curl; toggle works |
| 8 | Notifications: tray balloon + SMTP | test mail + tray balloon on this PC |
| 9 | Avalonia UI: shared views + desktop head (Windows + Linux) + browser head | UI drives timers, shows countdown; browser head served over HTTP works; **desktop AOT for linux-x64 / linux-arm64, win-x64 self-contained** |
| 10 | Agent + master pairing | two-box test: master shuts down agent host |
| 11 | CI release artifacts | tagged release builds all artifacts (AOT exes + `wwwroot`) |
| 12 | Docs polish | README complete, screenshots |

## 14. .NET 12 readiness — full list in `docs/dotnet12-readiness.md`

Rule: **avoid every construct on the list, and the net12.0 bump is a `TargetFramework` change only.**
Published so far (12 Preview 1; the docs list is a WIP):

| Change | How we stay clear |
|---|---|
| AOT publish skips the `Build` target | no `BeforeBuild`/`AfterBuild`/`PreBuildEvent` — only `CoreCompile`, `Compile`, `Publish` hooks; UI projects pin `<UseOptimizedPublish>false</UseOptimizedPublish>` (Avalonia resources, #22465) |
| `NativeLibrary.Load/TryLoad` reject `""` | never call them; `LibraryImport` P/Invoke only |
| Linux TLS IP-name checks now follow Windows rules | we pin cert SHA-256 fingerprints, never validate names |
| `SslStream` doesn't revalidate on resumed TLS sessions | agent listener disables session resumption / per-connection proof (verify API in phase 10) |
| `rollForwardOnNoCandidateFx` / `applyPatches` gone | never written to runtimeconfig |
| `AssemblyBuilder` modifier ordering | no `Reflection.Emit` (AOT rule already) |
| ARM32 Linux + x86 Windows SDK no longer built | targets are win-x64, linux-x64, linux-arm64 only |
| VARIANT marshalling PNSE without built-in COM | no COM interop, blittable P/Invoke only |
| `Convert` Base64 rejects non-canonical padding (.NET 11) | fingerprints are hex, never Base64 |
| macOS framework paths, TarFile, ActivitySource, MSBuild path chars | not used |

Plus the .NET 11 rules already in force: catch inside `BackgroundService.ExecuteAsync` (Host throws
on failure), no non-blittable `UnmanagedCallersOnly`, `lib` prefix only for native *libraries*.
Bump checklist: SDK in `global.json` → 12.x, all TFMs → net12.0, `-warnaserror` on both OSes, AOT
publish still finds its hooks, re-run the agent TLS pairing test, re-read the WIP list (~Feb 2027).

## 15. Risks / open

- AOT + Kestrel: verify the API host publishes clean under `PublishAot` in phase 1 spike.
- `usbfs` control transfer while `usbhid` is bound (documented to work for this bridge; verify on Pi).
- arm64 Pi build: cross-compile AOT from CI (never compile on a 1 GB Pi).
- Agent pairing race: first-claim wins by design; document how to reset and how to harden
  (optional pairing window / pre-shared code) if wanted.
- Avalonia browser head: bundle size / load time (~10–20 MB Wasm); must be served as
  `application/wasm`; calls reach the API same-origin. Verify in phase 9.
- Avalonia is third-party (v12.x); XAML is WPF-like but not identical — the shared UI project
  has to stay free of platform calls (interface, not `Process.Start`).
- Linux desktop head needs an X11/Wayland session and a StatusNotifierItem/AppIndicator host for
  the tray icon. Headless boxes skip the desktop head and use the browser head (or the API).
- Avalonia NativeAOT: supported (XAML compiled at build, `x:CompileBindings`) but third-party
  controls may not be AOT-clean — pick the chart control by the phase-1 spike. Fallback: the UI
  becomes self-contained JIT, everything else stays AOT.
- "Optimized" AOT publish (default-on in 11 RC2 and 12, opt-in in 11 GA) drops Avalonia's XAML
  resource item (Avalonia #22465, sdk #56645) — mitigated by `UseOptimizedPublish=false`;
  re-test when Avalonia adapts.
- Avalonia 12.x packages target `net8.0` / `net10.0`; our `net11.0` projects reference them directly —
  confirm in the phase-1 spike (there may be no Avalonia `net11.0` build yet).
