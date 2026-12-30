# mecmon — agent guide

Independent rewrite of **UPSmart** (IDBK) for UPSes with the **MEC0003** USB bridge
(VID:PID `0001:0000`, product string `MEC0003`, "Mega(USB)"): Windows desktop app,
headless Linux daemon, multi-host shutdown agent.

**Source of truth is `docs/`; `context.md` is the handoff sheet.** Read them before coding —
this file is only the working summary.

## Current state

**Phase 1–9 done** — solution scaffold + CI skeleton + NativeAOT spike gate; driver layer +
`mec0003` driver (canonical model, Q1 parser, status bits/tokens, command table, delay grid,
factory/probe, conformance tests); transports (Windows HID, Linux usbfs, Fake), pacing
decorator, `DeviceDiscovery` (enumerate → match → paced probe → create), `UpsSampler`, and
`mecmonctl device probe` (live read verified on Windows, Q1 only). `DriverRegistry.Default`
lives in `src/Mecmon.Drivers/` (composition root) to avoid a Core↔driver project cycle.
Policy state machine (`ShutdownPolicy`, options, events/actions) with fake-clock tests:
grace timer, battery-low timer, mandatory self-test guard, explicit `CommitShutdown` →
ordered UPS output-off then OS shutdown actions, `dryRun` emits no actions, stale samples
ignored but deadlines still expire. Storage layer (`HistoryStore`, `HistoryWriter`,
`HistoryForecast`, `HistoryOptions`): SQLite schema/scaled sample round-trip, WAL +
incremental auto-vacuum, WAL-batched samples/events, age and size-cap retention pruning,
`mecmonctl history forecast` (`docs/retention.md`). Daemon host (`DaemonHost`), JSON
source-generated config with validation and hot reload (`docs/config.md`), `MecmonLogger`,
`IPaths`/`ISystemPower` platform seams, Linux/Windows paths, systemd `sd_notify`, fake
device support, systemd unit (`Type=notify`) and udev rule. API layer (`Mecmon.Api`:
`ApiServer`, `ApiHost`, `IApiBackend`, source-gen DTOs, bearer auth, SSE hub) wired into
`DaemonHost`: status/device/events/history/config/commands, manual `shutdown_os_and_ups`,
background history writer, serialized SQLite access, dynamic API listener reload, Unix
socket + optional HTTP. `mecmonctl`: status, device info/probe, history stats/query/forecast,
config get/set, command, shutdown, events (`docs/api.md`). Notifications (`Mecmon.Notify`):
queued/filtered `NotificationService`, MailKit SMTP (`SmtpEmailSender`), webhook JSON
(`WebhookNotificationSender`), message formatter, `IUserNotifier` seam, Windows Win32
`Shell_NotifyIcon` tray balloon (`WindowsBalloonNotifier`), daemon event dispatch +
config hot reload, `POST /api/v1/notify/test` and `mecmonctl notify test`. UI
(`Mecmon.Ui`: shared `MainView`/`MainViewModel`, `IUpsClient`, `HttpUpsClient`, custom
`HistoryChart`; `Mecmon.Ui.Desktop`: Windows in-process `DaemonHost` + `TrayIcon` states
and menus + HKCU Run autostart + Windows balloon, Linux Unix-socket client + `notify-send`;
`Mecmon.Ui.Browser`: Wasm head with `JSImport` origin/token and same-origin API; daemon
serves `wwwroot` via `MECMON_WWWROOT`/beside binary/`/usr/share/mecmon/wwwroot`).
UI has enterprise Log table (server-side paging/filter/sort/time range/UTC, audit events,
CSV/JSON/XLSX export, details/copy/multi-select, session presets), collapsible Store-style
sidebar, Segoe UI on desktop and embedded Selawik (OFL) in browser.WASM. `Mecmon.Logging`:
queued syslog (RFC 5424 UDP/TCP), Windows Event Log (`ReportEventW`) and OpenTelemetry
OTLP/HTTP JSON forwarding with config hot reload.

Next: **phase 10** — agent pairing. Remaining phase-1 placeholder: Agent `Program.cs`.
Phases remaining: 10 agent pairing · 11 release artifacts · 12 docs/README polish.

## Build & test

| Command | Notes |
|---|---|
| `dotnet build Mecmon.slnx -warnaserror` | any OS; warnings (incl. IL2xxx/IL3xxx) are errors |
| `dotnet test Mecmon.slnx` | xunit suites (9 test projects) |
| `dotnet test Mecmon.slnx --collect:"XPlat Code Coverage"` | coverage via coverlet.collector |
| `dotnet format Mecmon.slnx --verify-no-changes` | CI gate (whitespace, style analyzers, analyzers) |
| `dotnet publish src/Mecmon.Daemon -c Release -r linux-x64 -p:PublishAot=true` | needs `clang` + `zlib1g-dev` on Linux (`libicu76` at runtime); for `linux-arm64` add `-p:ObjCopyName=aarch64-linux-gnu-objcopy` and `gcc-aarch64-linux-gnu` |
| `dotnet publish src/ui/Mecmon.Ui.Desktop -c Release -r win-x64 --self-contained true` | Windows desktop (JIT, self-contained) |
| `dotnet publish src/ui/Mecmon.Ui.Browser -c Release -o artifacts/browser` | browser Wasm bundle in `artifacts/browser/wwwroot`; needs `dotnet workload install wasm-tools` |

WSL Debian on this PC is ready for the Linux gate: SDK 11.0.101 in
`/home/builduser/.dotnet`, `clang`, `gcc-aarch64-linux-gnu`, `libicu76`, `xvfb`.
`Mecmon.Ui.Browser` uses `Sdk="Microsoft.NET.Sdk.WebAssembly"` and the installed
`wasm-tools` workload; publish output has `wwwroot/` (index, `main.js`, `mecmon.js`,
`_framework/`). Static hosting can be exercised with `MECMON_WWWROOT=<.../wwwroot>`.

Toolchain: .NET 11 SDK 11.0.101 (`net11.0`), Avalonia 12.2.2, MailKit 5.2.1, xunit 2.9.3.

## Docs map

| File | Contents |
|---|---|
| `docs/PLAN.md` | locked decisions, layout, phases, retention maths, UI copy rules |
| `docs/retention.md` | SQLite schema/scaling, WAL/batching, retention pruning, forecast formula/calibration |
| `docs/config.md` | config paths, JSON schema/defaults/validation, hot reload, daemon options |
| `docs/api.md` | HTTP API endpoints/JSON/SSE, auth, command ids/warnings, `mecmonctl` commands |
| `docs/architecture.md` | driver/transport/canonical-model design, add-a-protocol checklist |
| `docs/protocol.md` | MEC0003 wire protocol, evidence, pacing/lock-up rules (mandatory) |
| `docs/compatibility.md` | in-scope UPSes/brands, how to check a new one |
| `docs/upsmart-features.md` | vendor app feature inventory + mapping to mecmon |
| `docs/shutdown-test.md` | verified `S03` output-off run (cut at T+3 min, clean shutdown) |
| `docs/dotnet12-readiness.md` | .NET 12 avoid-list (upgrade must be a TFM bump only) |
| `context.md` | development handoff notes, dev-environment state on this PC |

## Locked decisions (don't re-open without a reason)

- .NET 11 `net11.0`; **NativeAOT on Linux** (`linux-x64`, `linux-arm64`, Pi 3B+ floor);
  Windows = self-contained JIT (`win-x64`); browser head = Wasm (`net11.0-browser`).
- Avalonia UI: shared `Mecmon.Ui` + `Ui.Desktop` (Win+Linux) + `Ui.Browser`; tray via
  built-in `TrayIcon`.
- Driver-based: `IUpsDriver` + `IUpsDriverFactory` + compile-time `DriverRegistry`
  (no reflection). v1 registers **only `mec0003`**.
- SQLite (`Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3`,
  `SQLitePCL.Batteries_V2.Init()`), samples capped at 50 MiB, `history.maxSizeMb ≤ 50`.
- Kestrel minimal API + JSON source-gen; unix socket `/run/mecmon.sock` on Linux; TCP
  listener only when `api.http.enabled` (default off); bearer token mandatory when
  listen is not loopback. Windows tray hosts the core in-process.
- `mecmon-agent`: separate OS-agnostic binary; first-claim pairing then certificate-pinned
  mTLS (SHA-256 fingerprints, no name validation, no TLS session resumption).
- Names: binaries `mecmond`, `mecmonctl`, `mecmon-agent`; namespaces `Mecmon.*`; systemd
  `mecmon.service`, `mecmon-agent.service`; udev `99-mecmon.rules`; paths
  `%ProgramData%\mecmon\` / `/etc/mecmon/`, `/var/lib/mecmon/`.
- Shutdown policy: `onBatteryGraceSeconds=120`, `onBatteryLowSeconds=0`, `dryRun`,
  `shutdown.upsOutput = off | stayOff`, `shutdown.upsOutputDelayMinutes = 3` (`0x88`).
- Command ids use UPSmart's wording (`battery_test_10s`, `battery_low_voltage_test`,
  `switch_buzzer`, `cancel_test`, `cancel_shutdown`, `battery_test_minutes`,
  `shutdown_os_and_ups`); NUT names are aliases.
- **Do not add**: scheduler, SMS modem, SNMP, three-phase, battery management,
  NUT-protocol server, dynamic plugin loading (`docs/architecture.md` §10).
- UI copy is **model-neutral**: never "on this unit" / "not supported by this unit"; use
  "Some UPS models do not support these commands."

## Protocol rules that must hold in code (see `docs/protocol.md`)

- Channel: USB string descriptors — `GET_DESCRIPTOR` string, `wValue 0x0300|index`,
  `wIndex 0x0409`, wire `wLength 0x66`; on Windows `HidD_GetIndexedString` with
  `BufferLength = 100` (0x64). Any other length returns a stale cache. HID reports are dead.
- Commands = descriptor indices: `0x03` Q1 · `0x0c` I · `0x0d` F · `0x04` T · `0x05` TL ·
  `0x0b` CT/C · `0x07` Q · `0x06` T<n> (len `0x64 + (n%10) + ((n/10)<<4)`) · output-off
  `S<mm>` via delay grid in the high nibble, low nibble `8` = stay-off (`0x88` = 3 min);
  `0xf3` BL banned (locks bridges). Never probe indices outside the table.
- Delay grid: `0x18`=30 s, `0x28`=35 s, `0x38`=40 s, `0x48`=47 s, `0x58`=53 s (not "now"),
  `0x68`=60 s, `0x78`=2 min, `0x88`=3 min, `0x98`..`0xE8`=4..9 min.
- ≥ 500 ms between requests, single-flight, one talker per device; all-zero Q1 is
  discarded (power-up and occasional); failed poll ⇒ stale sample, never synthesise.
- Self-test guard: `T` sets `utility_fail` *and* `self_test` — ignore `utility_fail` while
  `self_test` is set or a battery test starts the shutdown timer.
- `shutdown_active` Q1 bit = acknowledgement of an output-off command.
- No cancel: `CT` (`0x0b`) does nothing on the KE-600 — a sent `S…` cannot be recalled.
- Q1 2nd byte can arrive as `0x03`/`0x04` (chip quirk) — validate and retry.

## Safety with hardware

`S…` cuts the UPS outlet (everything on it); `CT` does not cancel; `0x58` is 53 s; stop
UPSmart before touching the device (`Get-Process UPSmart | Stop-Process -Force`, it holds
the HID handle exclusively); keep ≥ 500 ms between requests; never probe unknown indices.

## Code conventions

- Style/analyzers are enforced: `.editorconfig` + `AnalysisLevel=latest-recommended` +
  `EnforceCodeStyleInBuild=true` in `Directory.Build.props`; all warnings (incl. style and
  IL2xxx/IL3xxx) are build errors. Tests share settings via `tests/Directory.Build.props`
  (xunit + coverlet.collector).
- AOT-safe everywhere: `LibraryImport` P/Invoke, blittable signatures, no reflection,
  no `Reflection.Emit`, source-generated `JsonSerializerContext`, no
  `Microsoft.Extensions.Configuration` binding, `<IsAotCompatible>true</IsAotCompatible>`
  on every lib; IL2xxx/IL3xxx warnings are errors.
- No `BeforeBuild`/`AfterBuild` hooks (use `CoreCompile`/`Compile`/`Publish`);
  UI projects pin `<UseOptimizedPublish>false</UseOptimizedPublish>`; no
  `NativeLibrary.Load("")`; fingerprints are hex, never Base64; no COM/VARIANT interop.
- Adding a protocol = new `Mecmon.Drivers.<Name>` project + one `DriverRegistry.Default`
  line + conformance tests; never touch sampler/policy/storage/API/UI.
- Licence Apache-2.0; never paste vendor code, binaries or assets (UPSmart.exe, `.qm`,
  icons, CHM, string dumps). Commit identity stays `gersur`.
- Do not add comments to code unless asked.
