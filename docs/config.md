# Configuration

`mecmond` reads a JSON file (System.Text.Json source-generated, camelCase):

| Platform | Config file | Data directory | Database |
|---|---|---|---|
| Linux | `/etc/mecmon/mecmon.json` | `/var/lib/mecmon/` | `/var/lib/mecmon/history.db` |
| Windows | `%ProgramData%\mecmon\mecmon.json` | `%ProgramData%\mecmon\` | `%ProgramData%\mecmon\history.db` |

`mecmond --config <path>` overrides the config path; `mecmond --check-config [--config <path>]`
validates and exits. If the file does not exist the defaults below are used. An invalid
file on startup makes `mecmond` log the validation error and exit with code 1. While
running, the file is polled; a changed file is parsed and applied without restart, and an
invalid reload is logged while the old configuration stays active.

## Example

```json
{
  "device": {
    "transport": "auto",
    "vendorId": "0001",
    "productId": "0000",
    "serialPort": null,
    "sampleIntervalSeconds": 2,
    "discoveryIntervalSeconds": 5
  },
  "shutdown": {
    "onBatteryGraceSeconds": 120,
    "onBatteryLowSeconds": 0,
    "dryRun": false,
    "upsOutput": "stayOff",
    "upsOutputDelayMinutes": 3
  },
  "history": {
    "enabled": true,
    "maxSizeMb": 50,
    "retentionDays": null,
    "batchCommitSeconds": 30
  },
  "api": {
    "http": { "enabled": false, "listen": "127.0.0.1:8080" },
    "unixSocket": "/run/mecmon.sock",
    "token": null
  },
  "notify": {
    "desktop": true,
    "smtp": null,
    "webhook": null,
    "events": []
  },
  "agent": { "enabled": false, "listen": "0.0.0.0:9443" },
  "log": { "level": "info" }
}
```

## `device`

- `transport`: `auto`, `usb`, `serial` or `fake`. Default `auto`.
  - `auto` / `usb`: OS USB enumeration (`HidD_*` on Windows, usbfs on Linux) with pacing
    and single-flight probing.
  - `fake`: built-in simulated MEC0003 UPS (nominal Q1 reply, firmware `V3.8`) for demos
    and tests.
  - `serial`: reserved and not wired in v1 (`mecmond` reports it as unsupported).
- `vendorId`, `productId`: hexadecimal USB ids filtered during enumeration. Defaults
  `0001` / `0000` (MEC0003 bridge).
- `serialPort`: required only when `transport` is `serial`.
- `sampleIntervalSeconds`: poll interval, minimum 1, default 2.
- `discoveryIntervalSeconds`: wait between rediscovery attempts when no UPS is present,
  minimum 1, default 5.

## `shutdown`

- `onBatteryGraceSeconds`: grace period after mains failure before shutdown is
  scheduled. Default 120; `0` schedules immediately.
- `onBatteryLowSeconds`: delay after `battery_low`; the earlier of the two deadlines
  wins. Default 0; `0` schedules immediately when low battery is reported.
- `dryRun`: when true the policy logs simulated shutdown events but sends no UPS command
  and does not request an OS shutdown. Default false.
- `upsOutput`: `off` or `stayOff`. Default `stayOff`.
  - `off`: issue the OS shutdown only; no UPS output-off command is sent.
  - `stayOff`: send the stay-off output-off command on the delay grid before the OS
    shutdown is issued.
- `upsOutputDelayMinutes`: 1–9 minutes on the fixed grid; default 3 (`0x88` is 3 min).
  A running self-test is ignored as a mains failure (`utility_fail` is suppressed while
  `self_test` is set).

## `history`

- `enabled`: default true. When false samples and events are dropped and no history is
  written.
- `maxSizeMb`: 1–50, default 50. Values above 50 are rejected at validation.
- `retentionDays`: positive days, or `null` for the capacity maximum. Values above the
  computed maximum are clamped with a warning.
- `batchCommitSeconds`: commit interval, minimum 1, default 30.

See `docs/retention.md` for the schema, scaling, pruning and forecast formula.

## `api`

- `api.http.enabled`: default false. When true `mecmond` listens on `api.http.listen`.
- `api.http.listen`: `IP:port`, default `127.0.0.1:8080`.
- `api.unixSocket`: Unix socket path on Linux, default `/run/mecmon.sock`; the Linux
  daemon always exposes this socket.
- `api.token`: bearer token for `/api/v1/*`; required whenever `api.http.listen` is not
  loopback. `/health` stays unauthenticated.

Endpoints, schemas, SSE events and `curl` examples are in `docs/api.md`. Changing
`api.*` restarts the API listeners on hot reload; the client should reconnect after a
short delay.

## `notify`

- `notify.desktop`: default true. The daemon shows a native tray balloon on Windows
  (`Shell_NotifyIcon`, AOT-safe Win32); on headless Linux the daemon logs the notification.
  The Avalonia desktop head (phase 9) supplies the same `IUserNotifier` seam in-process.
- `notify.smtp`: `null` or `{ host, port=587, useTls=true, username, password, from,
  to[] }`. Mail is sent with MailKit. With `useTls=true`, port 465 uses implicit TLS and
  other ports use STARTTLS; `useTls=false` sends plaintext. Authentication is attempted
  only when `username` is non-blank.
- `notify.webhook`: optional absolute `http`/`https` URL. Each notification posts JSON
  (`timestamp`, `event`, `title`, `message`, `host`, optional `detail`, `durationSeconds`,
  `statusTokens`, `inputVoltage`, `outputVoltage`, `loadPercent`, `batteryVoltage`); a
  non-2xx response is logged as a delivery failure.
- `notify.events`: optional filter of wire event names. An empty list notifies on all
  events. Recognised names: `power_lost`, `power_restored`, `battery_low`,
  `shutdown_scheduled`, `shutdown_cancelled`, `shutdown_started`, `ups_fault`,
  `self_test_started`, `self_test_finished`. Blank or unknown names are rejected.

Notifications are queued and delivered off the sampling loop; channel failures are logged
and do not stop monitoring. Changes to `notify.*` apply on config reload to subsequent
events. Use `mecmonctl notify test [--channel desktop|smtp|webhook|all]` or
`POST /api/v1/notify/test` to send a test notification (`docs/api.md`).

## `agent`

- `agent.enabled`: default false.
- `agent.listen`: `IP:port`, default `0.0.0.0:9443`.

The remote shutdown agent protocol is wired in phase 10.

## `log`

- `log.level`: `debug`, `info`, `warning` or `error`; default `info`.
- Logs go to standard output (systemd journald on Linux) with UTC timestamps and level
  labels. Changing `log.level` while running takes effect on reload.
- `log.syslog`: optional `{ "enabled": false, "host": "127.0.0.1", "port": 514,
  "protocol": "udp" | "tcp" }`; forwards policy and audit events as RFC 5424 frames
  (`facility=local0`, TCP uses RFC 6587 octet-count framing).
- `log.windowsEventLog`: optional `{ "enabled": false, "source": "mecmon" }`; writes events
  to the Windows Application event log via `ReportEventW` (Windows only; source must be
  registered for the account).
- `log.openTelemetry`: optional `{ "enabled": false,
  "endpoint": "http://127.0.0.1:4318/v1/logs" }`; posts OTLP/HTTP JSON log records
  (`service.name=mecmon`, `event.kind`, `log.module`, severity mapped to OTLP severity
  numbers). Forwarding failures are logged as warnings and never block UPS monitoring.
  Configuration changes apply on reload.

## Hot reload

Changes to `log.*` (including forwarding), `device.sampleIntervalSeconds`,
`device.discoveryIntervalSeconds` and `history.*` are applied immediately. `shutdown.*` changes are applied once the policy
is on mains (not during an active outage or scheduled shutdown); a manual
`shutdown_os_and_ups` command uses the current config immediately. Changes to
`device.transport`, ids or `serialPort` cause the current UPS session to be rediscovered.
`api.*` changes restart the API listeners. `PUT /api/v1/config` writes the validated
config atomically and runs the same reload path.
