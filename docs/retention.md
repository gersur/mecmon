# Storage, retention and forecast

`Mecmon.Storage` stores UPS samples, events and small metadata values in SQLite.
The database is opened by `HistoryStore.OpenAsync`; `HistoryWriter` batches writes
and enforces retention on every flush.

## Schema

```sql
CREATE TABLE samples(
    ts INTEGER PRIMARY KEY,
    in_v INTEGER,
    fault_v INTEGER,
    out_v INTEGER,
    load INTEGER,
    freq INTEGER,
    batt INTEGER,
    temp INTEGER,
    flags INTEGER
) WITHOUT ROWID;

CREATE TABLE events(
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    ts INTEGER NOT NULL,
    kind TEXT NOT NULL,
    detail TEXT
);

CREATE TABLE meta(
    k TEXT PRIMARY KEY,
    v TEXT NOT NULL
) WITHOUT ROWID;

CREATE INDEX events_ts ON events(ts);
```

- `ts` is a UTC Unix timestamp in seconds.
- Voltages (`in_v`, `fault_v`, `out_v`, `batt`), frequency and temperature are
  stored as integers scaled by 10 (`237.0 V` → `2370`, `13.4 V` → `134`,
  `49.8 Hz` → `498`, `29.0 °C` → `290`; values round half away from zero).
- `load` is an integer percent; `flags` is the raw `UpsFlags` bit mask.
- Unknown measurements are SQL `NULL`, never sentinels.

`PRAGMA auto_vacuum=INCREMENTAL` must be set before switching to WAL (and before
creating tables); an existing non-incremental database is vacuumed once on open.
The open connection sets `PRAGMA journal_mode=WAL`, `PRAGMA synchronous=NORMAL`
and `PRAGMA auto_vacuum=INCREMENTAL`.

## Retention enforcement

`HistoryWriter` keeps samples and events in memory and commits them as one
transaction every `history.batchCommitSeconds` (default 30 s). Disposing the
writer flushes anything still pending.

After each commit `HistoryStore.EnforceRetentionAsync`:

1. computes the effective retention from `history.maxSizeMb` (1–50 MiB, values
   above 50 rejected) and `history.retentionDays` (clamped to the capacity
   maximum, with a warning logged through the writer);
2. deletes samples and events older than the effective retention;
3. while the logical database size exceeds `history.maxSizeMb`, deletes the
   oldest samples (falling back to the oldest events only if no samples remain);
4. runs `PRAGMA incremental_vacuum` so the file actually shrinks.

## Forecast

The forecast uses a conservative **29.3 bytes per row** budget:

```text
rowsPerDay      = 86400 / sampleIntervalSeconds
dataBytesPerDay = rowsPerDay * 29.3
maxDays         = maxSizeMb * 1024 * 1024 / dataBytesPerDay
effectiveDays   = min(retentionDays ?? maxDays, maxDays)
```

| interval | rows/day | data/day | max days @ 50 MiB |
|---:|---:|---:|---:|
| 1 s | 86 400 | 2.53 MB | 20.7 |
| 2 s (default) | 43 200 | 1.27 MB | 41.4 |
| 5 s | 17 280 | 0.51 MB | 103 |
| 10 s | 8 640 | 0.25 MB | 207 |

`data/day` is decimal MB (1 000 000 bytes); the cap is 50 MiB (52 428 800 bytes).
The 5 s/10 s rows are rounded to the documented whole-day values.

### Calibration

A 200 000-row calibration through `HistoryStore` followed by `VACUUM` measured
**28.2 bytes/row** (5 636 096 bytes) with this SQLite version and schema. The
forecast keeps the earlier, slightly more conservative **29.3 bytes/row** figure
from `docs/PLAN.md`, so it under-promises retention days rather than over-promising.

The storage test suite verifies the table values, round-trip scaling, WAL and
incremental-auto-vacuum settings, age pruning, size-cap pruning and the 200 000-row
calibration.

## CLI

```text
mecmonctl history forecast [--interval seconds] [--max-size-mb mb]
                           [--retention-days days] [--db path]
```

Without `--db` the command prints the forecast only (current size `0 B`, oldest
sample `none`). With `--db` it opens the database, initializes the schema if
needed and includes the current size and oldest sample timestamp.

Example (`mecmonctl history forecast`):

```text
Sample interval: 2 s
Bytes per row: 29.3
Rows per day: 43200
Data per day: 1.27 MB
Max days at 50 MiB: 41.4
Configured retention: auto
Effective retention: 41.4 days
Current size: 0 B
Oldest sample: none
```
