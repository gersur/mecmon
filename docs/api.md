# HTTP API and `mecmonctl`

`mecmond` exposes a local HTTP/JSON API (Kestrel, source-generated JSON, SSE) on a
Unix socket and/or loopback TCP. The Avalonia desktop/browser heads and `mecmonctl`
are clients of this same API.

## Listeners and authentication

| Platform | Unix socket | TCP |
|---|---|---|
| Linux | always on `api.unixSocket` (default `/run/mecmon.sock`) | only when `api.http.enabled=true`, default `127.0.0.1:8080` |
| Windows | not used by `mecmond` (the tray app hosts the core in-process) | only when `api.http.enabled=true`, default `127.0.0.1:8080` |

- `api.http.enabled` is off by default. When enabled, bind `api.http.listen` (`IP:port`).
- `api.token` is optional; if set, every `/api/v1/*` request must send
  `Authorization: Bearer <token>`. It is **mandatory** whenever `api.http.listen` is not
  loopback (validated in config). `GET /health` is always unauthenticated.
- API changes (`api.http.*`, `api.unixSocket`, `api.token`) are applied on config reload;
  the listener is restarted shortly after the save response.
- The Unix socket is created with the daemon's umask/user; run `mecmonctl` as the daemon
  user or root, or grant the client group access to the socket path.
- Responses are JSON (`application/json`). Errors use
  `{"error":"message","errors":["..."]?}`; validation failures for config return `400`
  with the same error list as `mecmond --check-config`.

See `docs/config.md` for the config file and hot-reload rules.

## Endpoints

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/health` | liveness: `{"status":"ok"}` |
| `GET` | `/api/v1/status` | live UPS readings, device identity/capabilities, sampler and policy state |
| `GET` | `/api/v1/device` | device object from status; `404` when no UPS is connected |
| `GET` | `/api/v1/events` | Server-Sent Events stream of policy events | 
| `GET` | `/api/v1/history?from=&to=&step=` | recorded samples (optional downsampling bucket) |
| `GET` | `/api/v1/history/events?from=&to=&search=&severity=&module=&sort=&order=&offset=&limit=` | paged events/audit log (default 24 h, limit 100, max 1000) |
| `GET` | `/api/v1/history/stats` | retention forecast + current DB/sample/event counts |
| `GET` | `/api/v1/config` | active config |
| `PUT` | `/api/v1/config` | validate, atomically save and hot-reload config |
| `POST` | `/api/v1/commands` | execute a UPS command (or manual OS+UPS shutdown) |
| `POST` | `/api/v1/notify/test` | send a test notification through configured channels |
| `GET` | `/api/v1/agents` | reserved: returns `{"agents":[]}` |
| `POST` | `/api/v1/agents` | reserved: `501` until agent pairing |
| `DELETE` | `/api/v1/agents/{id}` | reserved: `501` until agent pairing |

### `GET /api/v1/status`

```json
{
  "timestamp": "2026-12-30T09:00:00+00:00",
  "connected": true,
  "device": {
    "path": "fake://mec0003",
    "driverId": "mec0003",
    "driverDisplayName": "MEC0003",
    "protocolFamily": "mec0003",
    "documentationUri": "https://github.com/gersur/mecmon",
    "identity": { "model": null, "firmware": "V3.8", "serial": null, "manufacturer": null },
    "capabilities": {
      "measurements": ["inputVoltage", "inputFaultVoltage", "outputVoltage", "loadPercent", "frequencyHz", "batteryVoltage", "temperatureC"],
      "commands": ["battery_test_10s", "battery_test_minutes", "battery_low_voltage_test", "cancel_test", "switch_buzzer", "shutdown_os_and_ups", "cancel_shutdown"],
      "outputOffDelays": [{ "id": "3m", "seconds": 180 }],
      "canCancelOutputOff": false
    }
  },
  "sample": {
    "timestamp": "2026-12-30T09:00:00+00:00",
    "inputVoltage": 237.0,
    "inputFaultVoltage": 0.0,
    "outputVoltage": 237.0,
    "loadPercent": 37,
    "frequencyHz": 50.0,
    "batteryVoltage": 13.4,
    "temperatureC": 29.0,
    "batteryChargePercent": null,
    "runtimeRemainingSeconds": null,
    "flags": {
      "onBattery": false, "batteryLow": false, "avrActive": false, "fault": false,
      "lineInteractive": false, "selfTest": false, "shutdownActive": false, "beeperEnabled": true
    },
    "statusTokens": ["OL"]
  },
  "stale": false,
  "lastError": null,
  "policy": {
    "state": "onMains",
    "stateSince": "2026-12-30T09:00:00+00:00",
    "outageStartedAt": null,
    "shutdownDeadline": null,
    "shutdownScheduledAt": null,
    "shutdownCommitted": false
  }
}
```

`connected` is true while a device session is active; `sample`/`device` are null when no
UPS is connected. Missing measurements are `null`, never sentinels. Policy states are
`onMains`, `onBattery`, `shuttingDown`. `shutdownDeadline` is set while on battery and
`shutdownScheduledAt` once shutdown is scheduled; `shutdownCommitted` becomes true when
the UPS/OS actions are issued.

### `GET /api/v1/events` (SSE)

`Content-Type: text/event-stream`. Frames use the policy event name as both the SSE
`event:` field and `kind` in the JSON data:

```
event: power_lost
data: {"timestamp":"2026-12-30T09:00:00+00:00","kind":"power_lost","detail":null,"durationSeconds":null}
```

Event kinds: `power_lost`, `power_restored`, `battery_low`, `shutdown_scheduled`,
`shutdown_cancelled`, `shutdown_started`, `ups_fault`, `self_test_started`,
`self_test_finished`. Manual commands that start shutdown also emit `shutdown_started`
(`detail` `manual`, `manual; dry-run`, or `dry-run`). A comment `: ping` is sent every
15 seconds when idle. Slow clients have a bounded 256-event queue; old events are dropped.

### `GET /api/v1/history`

Query parameters:

- `from`, `to`: ISO-8601 timestamps or Unix seconds. Defaults: `to = now`,
  `from = to - 24h`. `from` must not be after `to`.
- `step`: optional positive duration in seconds or with suffix `s`/`m`/`h`/`d`
  (for example `60`, `60s`, `5m`). Without `step`, raw samples are returned.

Response:

```json
{
  "from": "2026-12-30T00:00:00+00:00",
  "to": "2026-12-30T09:00:00+00:00",
  "stepSeconds": 60,
  "samples": [
    {
      "timestamp": "2026-12-30T00:00:00+00:00",
      "inputVoltage": 237.0, "inputFaultVoltage": 0.0, "outputVoltage": 237.0,
      "loadPercent": 37, "frequencyHz": 50.0, "batteryVoltage": 13.4, "temperatureC": 29.0,
      "flags": { "onBattery": false, "batteryLow": false, "avrActive": false, "fault": false,
                 "lineInteractive": false, "selfTest": false, "shutdownActive": false, "beeperEnabled": true },
      "sampleCount": 30
    }
  ]
}
```

With `step`, samples are grouped into epoch-aligned buckets (`floor(ts/step)*step`):
measurements are averaged over non-null readings, `loadPercent` is rounded, flags are
bitwise-ORed and `sampleCount` is the number of raw samples in the bucket. Timestamps are
UTC Unix seconds in SQLite; history is written in batches (`history.batchCommitSeconds`),
so the most recent samples can lag by up to one batch interval.

### `GET /api/v1/history/events`

Server-side paged event/audit log. Parameters: `from`, `to`, `search` (matches kind/detail),
`severity` (`Critical`/`Warning`/`Info`), `module` (`Power`/`Battery`/`Shutdown`/`UPS`/
`Config`/`Control`/`API`/`Agent`/`System`), `sort` (`Time`/`Severity`/`Module`/`Description`),
`order` (`asc`/`desc`, default `desc`), `offset`, `limit` (1–1000). Response:
`{from,to,total,offset,limit,hasMore,events:[{id,timestamp,kind,detail}]}`. Audit events
stored alongside policy events: `config_changed`, `command_executed`, `api_auth_failed`,
`api_token_used` (state-changing authenticated API calls), `agent_pairing` (pairing endpoint
attempts).

### `GET /api/v1/history/stats`

Returns configured interval, `bytesPerRow`, `rowsPerDay`, `dataBytesPerDay`, `maxDays`,
`maxSizeMb`, `configuredRetentionDays`, `effectiveRetentionDays`, `currentSizeBytes`,
`sampleCount`, `oldestSample`, `newestSample`, `eventCount` and `enabled`.

### `GET|PUT /api/v1/config`

- `GET` returns the active `MecmonConfig` JSON (`docs/config.md`).
- `PUT` accepts a complete config JSON document. It is parsed with `ConfigJson.Deserialize`
  (validates all fields), written atomically to the config path, and applied through the
  same hot-reload path as an external file edit. Invalid JSON/validation returns `400`
  with details and leaves the running config untouched.
- `shutdown.*` changes are applied when the policy is on mains; `device.transport`/ids/
  `serialPort` changes trigger rediscovery; `history.*` restarts the history writer;
  `api.*` changes restart listeners after the response.

### `POST /api/v1/commands`

Request: `{"id":"battery_test_minutes","minutes":5}` (`minutes` only for timed test).
Ids use UPSmart's wording:

| id | Meaning | Protocol |
|---|---|---|
| `battery_test_10s` | Battery Test 10 Seconds | `0x04` |
| `battery_low_voltage_test` | Battery Low Voltage Test | `0x05` |
| `battery_test_minutes` | Battery Test N Minute(s), `minutes` 1–99 | `0x06` |
| `switch_buzzer` | Switch Buzzer | `0x07` |
| `cancel_test` | Cancel Test | `0x0b` |
| `cancel_shutdown` | Cancel Shutdown (same index; does not cancel a sent stay-off on the KE-600) | `0x0b` |
| `shutdown_os_and_ups` | Manual shutdown: UPS output-off first (if `shutdown.upsOutput=stayOff` and not dry-run), then OS shutdown | `S<mm>` + OS |

Responses: `200` with `{"id":"...","status":"ok","reason":null}` when accepted; `409`
when the driver reports `notSupported`; `422` for `failed`; `503` when no UPS is
connected (`status: "unavailable"`); `400` for unknown ids, invalid minutes or malformed
JSON. `shutdown_os_and_ups` in `dryRun` logs/streams `shutdown_started` with
`reason: "dry-run"` and performs no UPS/OS action.

Command warnings (model-neutral; UI/docs copy):

- Battery test N minutes from 10 upward: "Not recommended — tests of 10 minutes or more may not run for the expected duration."
- Every battery test: "A battery test may not be cancellable and can run to completion."
- Switch Buzzer / Cancel Test / Cancel Shutdown: "Some UPS models do not support these commands."
- Shutdown OS and UPS: "The UPS output turns back on when you press the UPS button **or** when mains power returns."

### `POST /api/v1/notify/test`

Optional body `{"channel":"desktop"|"smtp"|"webhook"|"all"}`; an empty body or `all` sends
through every configured channel. Always `200` for a valid request, with per-channel
results:

```json
{
  "ok": false,
  "error": "One or more notification channels failed.",
  "results": [
    { "channel": "desktop", "success": true, "error": null },
    { "channel": "smtp", "success": false, "error": "connection refused" }
  ]
}
```

`400` for malformed JSON or an unknown channel; authentication is the same bearer rule as
other `/api/v1/*` routes. Channel configuration and payloads are described in
`docs/config.md` under `notify`. Policy events are also delivered to configured
notification channels independently of the SSE stream.

## Browser head and static hosting

When `api.http.enabled=true`, `mecmond` can serve the published Avalonia browser UI from
the same origin as the API (no CORS, no server-side rendering). It resolves the web root
in this order: the `MECMON_WWWROOT` environment variable, `wwwroot` beside the binary,
then `/usr/share/mecmon/wwwroot` on Linux. It serves static files and falls back to
`index.html` for client routes, while unmatched `/api/*` and `/health` paths stay `404`.

Build the bundle with the `wasm-tools` workload:

```bash
dotnet workload install wasm-tools
dotnet publish src/ui/Mecmon.Ui.Browser -c Release -o artifacts/browser
# serve artifacts/browser/wwwroot (or copy its contents to wwwroot beside mecmond)
```

The browser client uses `window.location.origin` and reads an optional bearer token from
the page query string: `http://host:8080/?token=<api.token>`. Static assets are public;
`/api/v1/*` keeps the normal bearer-auth rule. The desktop head (`Mecmon.Ui.Desktop`)
does not use HTTP on Windows: it hosts `mecmond` in-process; on Linux it connects to the
running daemon over `api.unixSocket` (or `--url`/`--socket`/`--token`/`--config`).
On Windows the tray menu includes a "Start with Windows" toggle (HKCU
`Software\Microsoft\Windows\CurrentVersion\Run`).

## `mecmonctl`

Global options: `--url <http://host:port>`, `--socket <path>`, `--token <token>`,
`--config <path>`. Without `--url`/`--socket`, Linux uses `api.unixSocket` from the
config file and Windows uses `api.http.listen` when enabled; token comes from `--token`,
`MECMON_API_TOKEN`, or the config file.

```text
mecmonctl device probe                         # direct USB probe, no daemon needed
mecmonctl device info                          # API /api/v1/device
mecmonctl status [--json]
mecmonctl history forecast [--interval s] [--max-size-mb mb] [--retention-days days] [--db path]
mecmonctl history stats [--json]
mecmonctl history query [--from time] [--to time] [--step duration]
mecmonctl config get
mecmonctl config set <file|->                  # PUT config
mecmonctl command <id> [--minutes N] [--json]
mecmonctl shutdown [--ups] [--json]            # command shutdown_os_and_ups
mecmonctl events [--count N] [--json]          # SSE stream
mecmonctl notify test [--channel desktop|smtp|webhook|all] [--json]
```

Exit code is `0` on success and `1` on API/validation/connection errors.

## Examples

```bash
# Linux (Unix socket)
curl --unix-socket /run/mecmon.sock http://localhost/api/v1/status
curl --unix-socket /run/mecmon.sock -X POST -H 'Content-Type: application/json' \
  -d '{"id":"battery_test_10s"}' http://localhost/api/v1/commands

# Loopback TCP (api.http.enabled=true)
curl http://127.0.0.1:8080/api/v1/status
curl -N http://127.0.0.1:8080/api/v1/events
curl -X PUT -H "Authorization: Bearer $MECMON_API_TOKEN" \
  -H 'Content-Type: application/json' --data-binary @mecmon.json \
  http://127.0.0.1:8080/api/v1/config
```

Agent pairing endpoints are intentionally `501` until phase 10; the agent process and
mTLS certificate pinning protocol are documented in `docs/agent.md` when implemented.
