using System.Globalization;
using Mecmon.Core;
using Microsoft.Data.Sqlite;

namespace Mecmon.Storage;

public sealed class HistoryStore : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    private HistoryStore(SqliteConnection connection, TimeProvider timeProvider)
    {
        _connection = connection;
        _timeProvider = timeProvider;
    }

    public static Task<HistoryStore> OpenAsync(string databasePath, CancellationToken ct)
    {
        return OpenAsync(databasePath, null, ct);
    }

    public static async Task<HistoryStore> OpenAsync(
        string databasePath,
        TimeProvider? timeProvider = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        SQLitePCL.Batteries_V2.Init();

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await ConfigureAsync(connection, ct).ConfigureAwait(false);
            await CreateSchemaAsync(connection, ct).ConfigureAwait(false);
            return new HistoryStore(connection, timeProvider ?? TimeProvider.System);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task InsertBatchAsync(
        IReadOnlyList<UpsSnapshot> samples,
        IReadOnlyList<HistoryEventEntry>? events = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(samples);
        events ??= Array.Empty<HistoryEventEntry>();

        if (samples.Count == 0 && events.Count == 0)
        {
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var transaction = await _connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            var sqliteTransaction = (SqliteTransaction)transaction;

            if (samples.Count > 0)
            {
                await using var command = _connection.CreateCommand();
                command.Transaction = sqliteTransaction;
                command.CommandText = """
                    INSERT OR REPLACE INTO samples(ts, in_v, fault_v, out_v, load, freq, batt, temp, flags)
                    VALUES ($ts, $in_v, $fault_v, $out_v, $load, $freq, $batt, $temp, $flags);
                    """;
                var ts = AddParameter(command, "$ts", SqliteType.Integer);
                var inV = AddParameter(command, "$in_v", SqliteType.Integer);
                var faultV = AddParameter(command, "$fault_v", SqliteType.Integer);
                var outV = AddParameter(command, "$out_v", SqliteType.Integer);
                var load = AddParameter(command, "$load", SqliteType.Integer);
                var freq = AddParameter(command, "$freq", SqliteType.Integer);
                var batt = AddParameter(command, "$batt", SqliteType.Integer);
                var temp = AddParameter(command, "$temp", SqliteType.Integer);
                var flags = AddParameter(command, "$flags", SqliteType.Integer);

                for (var i = 0; i < samples.Count; i++)
                {
                    var snapshot = samples[i];
                    ts.Value = snapshot.Timestamp.ToUnixTimeSeconds();
                    inV.Value = DbValue(Scale10(snapshot.InputVoltage));
                    faultV.Value = DbValue(Scale10(snapshot.InputFaultVoltage));
                    outV.Value = DbValue(Scale10(snapshot.OutputVoltage));
                    load.Value = DbValue(snapshot.LoadPercent);
                    freq.Value = DbValue(Scale10(snapshot.FrequencyHz));
                    batt.Value = DbValue(Scale10(snapshot.BatteryVoltage));
                    temp.Value = DbValue(Scale10(snapshot.TemperatureC));
                    flags.Value = (int)snapshot.Flags;
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            if (events.Count > 0)
            {
                await using var command = _connection.CreateCommand();
                command.Transaction = sqliteTransaction;
                command.CommandText = "INSERT INTO events(ts, kind, detail) VALUES ($ts, $kind, $detail);";
                var ts = AddParameter(command, "$ts", SqliteType.Integer);
                var kind = AddParameter(command, "$kind");
                var detail = AddParameter(command, "$detail");

                for (var i = 0; i < events.Count; i++)
                {
                    var item = events[i];
                    ts.Value = item.Timestamp.ToUnixTimeSeconds();
                    kind.Value = item.Kind;
                    detail.Value = item.Detail ?? (object)DBNull.Value;
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<HistorySample>> QuerySamplesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT ts, in_v, fault_v, out_v, load, freq, batt, temp, flags
                FROM samples
                WHERE ts >= $from AND ts <= $to
                ORDER BY ts;
                """;
            AddParameter(command, "$from", SqliteType.Integer).Value = from.ToUnixTimeSeconds();
            AddParameter(command, "$to", SqliteType.Integer).Value = to.ToUnixTimeSeconds();

            var samples = new List<HistorySample>();
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                samples.Add(new HistorySample(
                    DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0)),
                    Unscale10(reader, 1),
                    Unscale10(reader, 2),
                    Unscale10(reader, 3),
                    GetNullableInt32(reader, 4),
                    Unscale10(reader, 5),
                    Unscale10(reader, 6),
                    Unscale10(reader, 7),
                    (UpsFlags)reader.GetInt32(8)));
            }

            return samples;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<HistoryEvent>> QueryEventsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        int limit = 1000,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT id, ts, kind, detail
                FROM events
                WHERE ts >= $from AND ts <= $to
                ORDER BY ts, id
                LIMIT $limit;
                """;
            AddParameter(command, "$from", SqliteType.Integer).Value = from.ToUnixTimeSeconds();
            AddParameter(command, "$to", SqliteType.Integer).Value = to.ToUnixTimeSeconds();
            AddParameter(command, "$limit", SqliteType.Integer).Value = limit;

            var events = new List<HistoryEvent>();
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                events.Add(new HistoryEvent(
                    reader.GetInt64(0),
                    DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1)),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));
            }

            return events;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<HistoryEventPage> QueryEventsPageAsync(
        HistoryEventQuery query,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var countCommand = _connection.CreateCommand();
            var countWhere = new List<string>();
            AddEventFilters(countCommand, query, countWhere, "csev", "cmod");
            countCommand.CommandText = FormattableString.Invariant(
                $"SELECT COUNT(*) FROM events WHERE {string.Join(" AND ", countWhere)};");
            var total = Convert.ToInt64(
                await countCommand.ExecuteScalarAsync(ct).ConfigureAwait(false),
                CultureInfo.InvariantCulture);

            await using var command = _connection.CreateCommand();
            var where = new List<string>();
            AddEventFilters(command, query, where, "sev", "mod");
            var orderBy = BuildEventOrderBy(command, query);
            command.CommandText = FormattableString.Invariant(
                $"""
                SELECT id, ts, kind, detail
                FROM events
                WHERE {string.Join(" AND ", where)}
                ORDER BY {orderBy}
                LIMIT $limit OFFSET $offset;
                """);
            AddParameter(command, "$limit", SqliteType.Integer).Value = query.Limit;
            AddParameter(command, "$offset", SqliteType.Integer).Value = query.Offset;

            var events = new List<HistoryEvent>((int)Math.Min(query.Limit, total));
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                events.Add(new HistoryEvent(
                    reader.GetInt64(0),
                    DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1)),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));
            }

            return new HistoryEventPage(events, total);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetMetaAsync(string key, string value, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO meta(k, v) VALUES ($k, $v)
                ON CONFLICT(k) DO UPDATE SET v = excluded.v;
                """;
            AddParameter(command, "$k").Value = key;
            AddParameter(command, "$v").Value = value;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetMetaAsync(string key, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = "SELECT v FROM meta WHERE k = $k;";
            AddParameter(command, "$k").Value = key;
            var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<HistoryStats> GetStatsAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sizeBytes = await GetDatabaseSizeBytesAsync(ct).ConfigureAwait(false);
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM samples),
                    (SELECT MIN(ts) FROM samples),
                    (SELECT MAX(ts) FROM samples),
                    (SELECT COUNT(*) FROM events);
                """;
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return new HistoryStats(sizeBytes, 0, null, null, 0);
            }

            var sampleCount = reader.GetInt64(0);
            var oldest = reader.IsDBNull(1)
                ? (DateTimeOffset?)null
                : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1));
            var newest = reader.IsDBNull(2)
                ? (DateTimeOffset?)null
                : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(2));
            var eventCount = reader.GetInt64(3);
            return new HistoryStats(sizeBytes, sampleCount, oldest, newest, eventCount);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RetentionResult> EnforceRetentionAsync(
        HistoryOptions options,
        TimeSpan sampleInterval,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var forecast = HistoryForecast.Compute(sampleInterval, options);
            var cutoff = _timeProvider.GetUtcNow() - TimeSpan.FromDays(forecast.EffectiveRetentionDays);
            var cutoffUnix = cutoff.ToUnixTimeSeconds();
            var deletedSamples = await DeleteSamplesBeforeAsync(cutoffUnix, ct).ConfigureAwait(false);
            var deletedEvents = await DeleteEventsBeforeAsync(cutoffUnix, ct).ConfigureAwait(false);

            if (deletedSamples > 0 || deletedEvents > 0)
            {
                await IncrementalVacuumAsync(ct).ConfigureAwait(false);
            }

            var capBytes = (long)options.MaxSizeMb * 1024 * 1024;
            var sizeBytes = await GetDatabaseSizeBytesAsync(ct).ConfigureAwait(false);
            while (sizeBytes > capBytes)
            {
                var excess = sizeBytes - capBytes;
                var batch = (int)Math.Ceiling(excess / HistoryForecast.DefaultBytesPerRow) + 64;
                var removed = await DeleteOldestSamplesAsync(batch, ct).ConfigureAwait(false);
                if (removed == 0)
                {
                    removed = await DeleteOldestEventsAsync(batch, ct).ConfigureAwait(false);
                    if (removed == 0)
                    {
                        break;
                    }

                    deletedEvents += removed;
                }
                else
                {
                    deletedSamples += removed;
                }

                await IncrementalVacuumAsync(ct).ConfigureAwait(false);
                var nextSize = await GetDatabaseSizeBytesAsync(ct).ConfigureAwait(false);
                if (nextSize >= sizeBytes && removed == 0)
                {
                    break;
                }

                sizeBytes = nextSize;
            }

            return new RetentionResult(deletedSamples, deletedEvents, sizeBytes);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _connection.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task ConfigureAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                PRAGMA auto_vacuum=INCREMENTAL;
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                """;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA auto_vacuum;";
            var autoVacuum = Convert.ToInt64(
                await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (autoVacuum != 2)
            {
                await using var migrate = connection.CreateCommand();
                migrate.CommandText = "PRAGMA auto_vacuum=INCREMENTAL; VACUUM;";
                await migrate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task CreateSchemaAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS samples(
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
            CREATE TABLE IF NOT EXISTS events(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                kind TEXT NOT NULL,
                detail TEXT
            );
            CREATE TABLE IF NOT EXISTS meta(
                k TEXT PRIMARY KEY,
                v TEXT NOT NULL
            ) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS events_ts ON events(ts);
            """;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddEventFilters(
        SqliteCommand command,
        HistoryEventQuery query,
        List<string> where,
        string severityPrefix,
        string modulePrefix)
    {
        where.Add("ts >= $from");
        where.Add("ts <= $to");
        AddParameter(command, "$from", SqliteType.Integer).Value = query.From.ToUnixTimeSeconds();
        AddParameter(command, "$to", SqliteType.Integer).Value = query.To.ToUnixTimeSeconds();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            where.Add("instr(lower(kind || ' ' || coalesce(detail, '')), lower($search)) > 0");
            AddParameter(command, "$search").Value = query.Search.Trim();
        }

        if (!string.IsNullOrWhiteSpace(query.Severity))
        {
            AddKindFilter(
                command,
                where,
                LogEventCatalog.KindsForSeverity(query.Severity),
                severityPrefix);
        }

        if (!string.IsNullOrWhiteSpace(query.Module))
        {
            AddKindFilter(
                command,
                where,
                LogEventCatalog.KindsForModule(query.Module),
                modulePrefix);
        }
    }

    private static void AddKindFilter(
        SqliteCommand command,
        List<string> where,
        string[] kinds,
        string prefix)
    {
        if (kinds.Length == 0)
        {
            where.Add("0 = 1");
            return;
        }

        var names = new string[kinds.Length];
        for (var i = 0; i < kinds.Length; i++)
        {
            names[i] = FormattableString.Invariant($"${prefix}{i}");
            AddParameter(command, names[i]).Value = kinds[i];
        }

        where.Add(FormattableString.Invariant($"kind IN ({string.Join(", ", names)})"));
    }

    private static string BuildEventOrderBy(SqliteCommand command, HistoryEventQuery query)
    {
        var direction = query.Descending ? "DESC" : "ASC";
        if (string.Equals(query.SortBy, "Severity", StringComparison.Ordinal))
        {
            var cases = new List<string>();
            var parameterIndex = 0;
            for (var rank = 0; rank < LogEventCatalog.Severities.Count; rank++)
            {
                var kinds = LogEventCatalog.KindsForSeverity(LogEventCatalog.Severities[rank]);
                for (var i = 0; i < kinds.Length; i++)
                {
                    var name = FormattableString.Invariant($"$sortsev{parameterIndex++}");
                    AddParameter(command, name).Value = kinds[i];
                    cases.Add(FormattableString.Invariant($"WHEN {name} THEN {rank}"));
                }
            }

            return FormattableString.Invariant(
                $"CASE kind {string.Join(' ', cases)} ELSE 9 END {direction}, ts DESC, id DESC");
        }

        if (string.Equals(query.SortBy, "Module", StringComparison.Ordinal))
        {
            var cases = new List<string>();
            var parameterIndex = 0;
            for (var rank = 0; rank < LogEventCatalog.Modules.Count; rank++)
            {
                var kinds = LogEventCatalog.KindsForModule(LogEventCatalog.Modules[rank]);
                for (var i = 0; i < kinds.Length; i++)
                {
                    var name = FormattableString.Invariant($"$sortmod{parameterIndex++}");
                    AddParameter(command, name).Value = kinds[i];
                    cases.Add(FormattableString.Invariant($"WHEN {name} THEN {rank}"));
                }
            }

            return FormattableString.Invariant(
                $"CASE kind {string.Join(' ', cases)} ELSE 99 END {direction}, ts DESC, id DESC");
        }

        if (string.Equals(query.SortBy, "Description", StringComparison.Ordinal))
        {
            return FormattableString.Invariant(
                $"lower(kind || ' ' || coalesce(detail, '')) {direction}, ts DESC, id DESC");
        }

        return FormattableString.Invariant($"ts {direction}, id {direction}");
    }

    private static SqliteParameter AddParameter(SqliteCommand command, string name, SqliteType type = SqliteType.Text)
    {
        return command.Parameters.Add(name, type);
    }

    private static long? Scale10(double? value)
    {
        return value is null
            ? null
            : (long)Math.Round(value.Value * 10, MidpointRounding.AwayFromZero);
    }

    private static double? Unscale10(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal) / 10.0;
    }

    private static int? GetNullableInt32(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    private static object DbValue(long? value)
    {
        return value.HasValue ? value.Value : DBNull.Value;
    }

    private static object DbValue(int? value)
    {
        return value.HasValue ? value.Value : DBNull.Value;
    }

    private async Task<long> GetDatabaseSizeBytesAsync(CancellationToken ct)
    {
        var pageCount = await ExecuteScalarLongAsync("PRAGMA page_count;", ct).ConfigureAwait(false);
        var pageSize = await ExecuteScalarLongAsync("PRAGMA page_size;", ct).ConfigureAwait(false);
        return pageCount * pageSize;
    }

    private async Task<long> ExecuteScalarLongAsync(string sql, CancellationToken ct)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private async Task<int> DeleteSamplesBeforeAsync(long cutoffUnix, CancellationToken ct)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM samples WHERE ts < $cutoff;";
        AddParameter(command, "$cutoff", SqliteType.Integer).Value = cutoffUnix;
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<int> DeleteEventsBeforeAsync(long cutoffUnix, CancellationToken ct)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM events WHERE ts < $cutoff;";
        AddParameter(command, "$cutoff", SqliteType.Integer).Value = cutoffUnix;
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<int> DeleteOldestSamplesAsync(int limit, CancellationToken ct)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = """
            DELETE FROM samples
            WHERE ts IN (SELECT ts FROM samples ORDER BY ts LIMIT $limit);
            """;
        AddParameter(command, "$limit", SqliteType.Integer).Value = limit;
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<int> DeleteOldestEventsAsync(int limit, CancellationToken ct)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = """
            DELETE FROM events
            WHERE id IN (SELECT id FROM events ORDER BY ts, id LIMIT $limit);
            """;
        AddParameter(command, "$limit", SqliteType.Integer).Value = limit;
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task IncrementalVacuumAsync(CancellationToken ct)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA incremental_vacuum;";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
