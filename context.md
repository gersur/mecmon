# mecmon — development context (handoff)

`docs/` is the source of truth; `AGENTS.md` is the working summary. This file is the short
continuation sheet. Repo: `https://github.com/gersur/mecmon` (`master`), local
`C:\Users\ger_2\Project\mecmon`, Apache-2.0, commit identity
`gersur <1871841+gersur@users.noreply.github.com>`. Hardware: **Kenika KE-600** MEC0003
bridge (`0001:0000`, firmware `V3.8`).

## State

**Phases 1–9 done; next is phase 10 — agent pairing (`docs/config.md` / `docs/api.md` cover notifications/API/UI).**

- Scaffold/CI/AOT gate, driver layer + `mec0003` driver, transports (Windows HID, Linux
  usbfs, Fake), pacing/discovery/sampler, `mecmonctl device probe` (Windows live read
  verified, Q1 only), policy state machine, SQLite storage/retention/forecast
  (`mecmonctl history forecast`), and daemon host/config/logging/systemd/udev.
- Phase 7: `Mecmon.Api` (`ApiServer`/`ApiHost`/`IApiBackend`, source-gen DTOs, bearer auth,
  SSE event hub), `DaemonHost` API endpoints (status/device/events/history/config/commands,
  manual shutdown, background history writer, serialized SQLite, dynamic listener reload,
  Unix socket + optional HTTP), and `mecmonctl` status/device info/history stats/query/
  config get|set/command/shutdown/events.
- Phase 8: `Mecmon.Notify` (`NotificationService` queue/filter, MailKit SMTP, webhook JSON,
  formatter, `LoggingUserNotifier`), `IUserNotifier` seam in Core, `WindowsBalloonNotifier`
  (`Shell_NotifyIcon` Win32 tray balloon), daemon notification lifecycle/hot reload/event
  dispatch, `POST /api/v1/notify/test`, `mecmonctl notify test`, `notify.*` validation.
- Phase 9: shared Avalonia UI (`MainView`/`MainViewModel`, `IUpsClient`/`HttpUpsClient`,
  custom `HistoryChart`, power-flow infographic, status LEDs, Store-style collapsible
  sidebar, enterprise Log table with server-side paging/filter/sort/time-range/UTC, audit
  events, CSV/JSON/XLSX export, details/copy/multi-select, session presets; SMTP modal,
  forwarding settings), desktop head (Windows in-process `DaemonHost`, tray `TrayIcon`
  color/menu/HKCU Run autostart, Windows balloon; Linux Unix-socket client + `notify-send`),
  browser Wasm head (`Sdk="Microsoft.NET.Sdk.WebAssembly"`, `JSImport` origin/token,
  same-origin API, embedded Selawik font), daemon static `wwwroot` hosting/fallback with
  `MECMON_WWWROOT`/beside binary/`/usr/share/mecmon/wwwroot`. `Mecmon.Logging`: syslog,
  Windows Event Log, OpenTelemetry forwarding; `LogEventCatalog` audit kinds.
- Recent modules: `ShutdownPolicy`/`ShutdownPolicyOptions`/`PolicyEvent`,
  `HistoryStore`/`HistoryWriter`/`HistoryForecast`/`HistoryOptions` (`docs/retention.md`),
  `DaemonHost`, `MecmonConfig` + `ConfigJson` + `MecmonLogger` (`docs/config.md`),
  `PlatformPaths`/`PlatformSystemPower`/`SystemdNotifier`, fake MEC0003 transport,
  `ApiModels`/`ApiServer`/`IApiBackend`, `CliApi`, `NotificationContent`/`NotificationService`,
  `SmtpEmailSender`, `WebhookNotificationSender`, `HttpUpsClient`/`UiModels`/`MainViewModel`,
  `InProcessUpsClient`, `WindowsAutostart`, `LinuxNotifySendNotifier`, `LogForwardingService`,
  `SyslogForwarder`, `WindowsEventLogForwarder`, `OpenTelemetryForwarder`, `LogEventCatalog`.
- Remaining placeholder: Agent `Program.cs`; phase 10+.
- Phases remaining: 10 agent pairing · 11 release artifacts · 12 docs/README polish.

### Gates passed locally

- **9:** UI tests (15), Logging tests (4), static hosting + paged/audited events API tests,
  Windows desktop in-process smoke (`127.0.0.1` API responds), Windows win-x64
  self-contained publish, Linux x64 desktop NativeAOT publish, browser Wasm publish
  (`wasm-tools` installed), daemon serving `wwwroot` files + `/api/v1/status`, and headless
  Chrome CDP load showing live fake UPS data/history/settings. All 266 tests pass;
  build/format clean.
- **8:** Notify tests (8, local SMTP/HTTP sink servers), API/CLI/daemon notification tests,
  Windows `mecmonctl notify test --channel desktop` + dry-run shutdown event with
  `Shell_NotifyIcon` balloon success, Linux x64 NativeAOT publish of `mecmond`/`mecmonctl`
  with MailKit (no IL warnings). All 244 tests pass; build/format clean.
- **7:** API/CLI tests (17) + daemon integration (status/history/config PUT dryRun toggle/
  commands/HTTP listener enable-disable), Linux WSL daemon/API tests, curl health/status,
  `mecmonctl` smoke on Windows HTTP and WSL Unix socket, Linux x64 NativeAOT publish of
  `mecmond` and `mecmonctl` (no IL warnings).
- **6:** config validation/hot reload, logging levels, daemon host fake UPS + history +
  `sd_notify`, `mecmond --config` / `--check-config`, WSL Linux AOT publish + smoke.
  Pi `systemctl start mecmon` still needs real hardware.
- **5:** SQLite schema/scaling/WAL/incremental vacuum, batched writer, age + 50 MiB cap
  pruning, forecast CLI; 200k-row calibration measured **28.2 bytes/row** (forecast keeps
  the conservative 29.3 from `docs/PLAN.md`).
- **4:** grace/battery-low timers, self-test guard, stale handling, `dryRun`, explicit
  `CommitShutdown` → ordered `UpsOutputOff` then `OsShutdown`, cancel on mains restore
  before commit.
- **3:** Windows HID / Linux usbfs / Fake, pacing ≥500 ms single-flight, discovery/sampler,
  Windows live Q1 read (`236 V in / 235 V out`, 53 %, 49.8 Hz, 13.6 V batt, 29 °C).
  Linux usbfs on the Pi still unverified.
- **1–2:** build/test/format clean, Linux x64/arm64 NativeAOT publishes, conformance tests.

## Docs map

| File | Contents |
|---|---|
| `docs/PLAN.md` | locked decisions, layout, phases, retention maths, UI rules |
| `docs/protocol.md` | MEC0003 wire protocol, evidence, delay grid, pacing safety |
| `docs/architecture.md` | driver/transport/canonical model, add-a-protocol checklist |
| `docs/retention.md` | SQLite schema/scaling, pruning, forecast formula |
| `docs/config.md` | paths, JSON defaults/validation, hot reload, daemon options |
| `docs/api.md` | HTTP API endpoints/JSON/SSE, auth, command ids/warnings, `mecmonctl` |
| `docs/compatibility.md` | UPS/brand scope and checks |
| `docs/upsmart-features.md` | vendor feature inventory → mecmon mapping |
| `docs/shutdown-test.md` | verified `S03` output-off run |
| `docs/dotnet12-readiness.md` | .NET 12 avoid-list |

## Must-know facts

- **Runtime:** .NET 11 (`net11.0`, SDK `11.0.101`), Avalonia 12.2.2, NativeAOT on Linux
  (`linux-x64`, `linux-arm64`), self-contained JIT on Windows, Wasm browser head
  (`wasm-tools` installed; `Microsoft.NET.Sdk.WebAssembly`). AOT-safe everywhere: no
  reflection, source-generated JSON, `LibraryImport` P/Invoke.
- **Protocol:** Q1 over USB string descriptors; wire `wLength = 0x66`, Windows
  `BufferLength = 100`; ≥500 ms between requests, single-flight, one talker; never probe
  unknown indices; all-zero/bad Q1 discarded; self-test sets `utility_fail` + `self_test`
  (guard required); `shutdown_active` acknowledges `S…`; `CT`/`0x0b` does **not** cancel;
  `0x58` = 53 s not immediate; `S03` (`0x88`) = 3 min stay-off verified.
- **Safety with hardware:** `S…` cuts the UPS outlet; stop UPSmart before touching the
  device (`Get-Process UPSmart | Stop-Process -Force`; holds HID exclusively).
- **Config/daemon:** Linux `/etc/mecmon/mecmon.json`, `/var/lib/mecmon/history.db`,
  `/run/mecmon.sock`; Windows `%ProgramData%\mecmon\`. `mecmond` uses `Type=notify`
  (`READY=1`/`STOPPING=1`); missing config uses defaults; invalid reload keeps old config;
  `transport=fake` runs the whole core without hardware.
- **Open/unverified:** Linux usbfs on the Pi; `T<n>` decode for n ≥ 10 (UI warns ≥10 min);
  mains-cycle auto-restart after stay-off (expected yes); wake-up `0x0a`.

## Commands / environment

```bash
dotnet build Mecmon.slnx -warnaserror
dotnet test Mecmon.slnx
dotnet format Mecmon.slnx --verify-no-changes
dotnet publish src/Mecmon.Daemon -c Release -r linux-x64 -p:PublishAot=true   # Linux/clang
```

- Windows dev box: .NET SDKs 10.0.204/11.0.101, git, Node, rust; Python `python` is a Hermes
  venv (no pip), `py -3` has `capstone`/`pefile`; `gh` not installed; WSL2 Debian (stopped).
- WSL Debian: SDK in `/home/builduser/.dotnet` (not on default PATH), `clang`,
  `zlib1g-dev`, `libicu76`, `xvfb`, `gcc-aarch64-linux-gnu` + binutils; publish from
  `/mnt/c/...` with `--artifacts-path` to avoid bin/obj churn; arm64 needs
  `-p:ObjCopyName=aarch64-linux-gnu-objcopy`.
- CI: `.github/workflows/{ci,release}.yml`; `ci` build/test/format on Ubuntu+Windows,
  Linux AOT x64/arm64 publish, binary smoke run (`mecmond --check-config`,
  `mecmonctl history forecast`, `mecmon-agent`), Windows desktop publish.
- `Mecmon.Ui.Browser` needs the `wasm-tools` workload (installed on this PC); browser
  static root is `MECMON_WWWROOT`, `wwwroot` beside `mecmond`, or `/usr/share/mecmon/wwwroot`.
  Browser token is passed as `?token=<api.token>`; static assets are public.
- CI actions emit Node.js 20 deprecation warnings (non-failing).

## Guardrails

- Apache-2.0; never paste vendor code/binaries/assets; no competitor wording in UI copy;
  UI copy is model-neutral ("Some UPS models do not support these commands.").
- No scheduler, SMS modem, SNMP, three-phase, battery management, NUT server, dynamic
  plugin loading. Adding a protocol = new driver project + one registry line only.
- Only commit/push when explicitly asked; keep identity `gersur`; no comments in code
  unless asked.

## Timeline

2026-12-27/28 RE sessions and live `S03` shutdown test; docs written. 2026-12-28 docs
review, compatibility, README, licence. 2026-12-29 repo renamed `mecmon`, first push.
2026-12-30 phases 2–6 built, tested and pushed; CI smoke fix for CLI; phase 7 API/CLI built,
tested and pushed (`02051b3`); phase 8 notifications built/pushed (244 tests, local
SMTP/webhook sinks, Windows tray balloon API smoke, Linux AOT); phase 9 UI built and
verified locally (254 tests, Windows desktop in-process smoke + publish, Linux AOT desktop,
browser Wasm publish + headless Chrome live data, daemon static hosting).
