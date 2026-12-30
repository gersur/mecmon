using System.Globalization;
using Mecmon.Core;
using Mecmon.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace Mecmon.Storage.Tests;

public sealed class HistoryStoreTests
{
    [Fact]
    public async Task OpenAsync_creates_the_schema_and_returns_empty_stats()
    {
        using var database = new TempDatabase();

        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None);

        var stats = await store.GetStatsAsync(CancellationToken.None);
        Assert.Equal(0, stats.SampleCount);
        Assert.Equal(0, stats.EventCount);
        Assert.Null(stats.OldestSample);
        Assert.Null(stats.NewestSample);
        Assert.True(stats.CurrentSizeBytes > 0);

        await using var connection = await OpenRawAsync(database.DatabasePath);
        Assert.Equal("wal", await ScalarStringAsync(connection, "PRAGMA journal_mode;"));
        Assert.Equal(2, await ScalarLongAsync(connection, "PRAGMA auto_vacuum;"));
        Assert.Equal(3, await ScalarLongAsync(
            connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('samples', 'events', 'meta');"));
    }

    [Fact]
    public async Task Meta_values_round_trip_and_are_updated()
    {
        using var database = new TempDatabase();
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None);

        Assert.Null(await store.GetMetaAsync("schema", CancellationToken.None));
        await store.SetMetaAsync("schema", "1", CancellationToken.None);
        Assert.Equal("1", await store.GetMetaAsync("schema", CancellationToken.None));
        await store.SetMetaAsync("schema", "2", CancellationToken.None);

        Assert.Equal("2", await store.GetMetaAsync("schema", CancellationToken.None));
    }

    [Fact]
    public async Task InsertBatch_scales_samples_and_query_round_trips_them()
    {
        using var database = new TempDatabase();
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None);
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var snapshot = new UpsSnapshot(
            timestamp,
            237.04,
            1.24,
            238.46,
            37,
            49.84,
            13.44,
            29.04,
            null,
            null,
            UpsFlags.OnBattery | UpsFlags.AvrActive | UpsFlags.BeeperEnabled,
            UpsStatusTokens.Derive(UpsFlags.None, 237.04, 238.46));
        var empty = new UpsSnapshot(
            timestamp.AddSeconds(1),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            UpsFlags.None,
            UpsStatusTokens.Derive(UpsFlags.None, null, null));

        await store.InsertBatchAsync([snapshot, empty], null, CancellationToken.None);

        var samples = await store.QuerySamplesAsync(
            timestamp.AddSeconds(-1),
            timestamp.AddSeconds(2),
            CancellationToken.None);
        Assert.Equal(2, samples.Count);
        Assert.Equal(timestamp, samples[0].Timestamp);
        Assert.Equal(237.0, samples[0].InputVoltage);
        Assert.Equal(1.2, samples[0].InputFaultVoltage);
        Assert.Equal(238.5, samples[0].OutputVoltage);
        Assert.Equal(37, samples[0].LoadPercent);
        Assert.Equal(49.8, samples[0].FrequencyHz);
        Assert.Equal(13.4, samples[0].BatteryVoltage);
        Assert.Equal(29.0, samples[0].TemperatureC);
        Assert.Equal(snapshot.Flags, samples[0].Flags);
        Assert.Null(samples[1].InputVoltage);
        Assert.Null(samples[1].LoadPercent);
        Assert.Null(samples[1].FrequencyHz);
        Assert.Equal(UpsFlags.None, samples[1].Flags);

        await using var connection = await OpenRawAsync(database.DatabasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT in_v, fault_v, out_v, load, freq, batt, temp, flags
            FROM samples WHERE ts = $ts;
            """;
        command.Parameters.AddWithValue("$ts", timestamp.ToUnixTimeSeconds());
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2370, reader.GetInt64(0));
        Assert.Equal(12, reader.GetInt64(1));
        Assert.Equal(2385, reader.GetInt64(2));
        Assert.Equal(37, reader.GetInt64(3));
        Assert.Equal(498, reader.GetInt64(4));
        Assert.Equal(134, reader.GetInt64(5));
        Assert.Equal(290, reader.GetInt64(6));
        Assert.Equal((int)snapshot.Flags, reader.GetInt32(7));
    }

    [Fact]
    public async Task InsertBatch_replaces_a_sample_with_the_same_timestamp()
    {
        using var database = new TempDatabase();
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None);
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var first = CreateSnapshot(timestamp, 10);
        var second = CreateSnapshot(timestamp, 20);

        await store.InsertBatchAsync([first], null, CancellationToken.None);
        await store.InsertBatchAsync([second], null, CancellationToken.None);

        var stats = await store.GetStatsAsync(CancellationToken.None);
        var samples = await store.QuerySamplesAsync(timestamp, timestamp, CancellationToken.None);
        Assert.Equal(1, stats.SampleCount);
        Assert.Equal(20, Assert.Single(samples).LoadPercent);
    }

    [Fact]
    public async Task Events_round_trip_in_timestamp_order()
    {
        using var database = new TempDatabase();
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None);
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var entries = new[]
        {
            new HistoryEventEntry(timestamp.AddSeconds(2), "power_restored", null),
            new HistoryEventEntry(timestamp, "power_lost", "on_battery"),
            new HistoryEventEntry(timestamp.AddSeconds(1), "shutdown_scheduled", "on_battery_grace"),
        };

        await store.InsertBatchAsync(Array.Empty<UpsSnapshot>(), entries, CancellationToken.None);

        var events = await store.QueryEventsAsync(
            timestamp.AddSeconds(-1),
            timestamp.AddSeconds(3),
            ct: CancellationToken.None);
        Assert.Equal(3, events.Count);
        Assert.Equal("power_lost", events[0].Kind);
        Assert.Equal("on_battery", events[0].Detail);
        Assert.Equal(timestamp, events[0].Timestamp);
        Assert.Equal("shutdown_scheduled", events[1].Kind);
        Assert.Equal("power_restored", events[2].Kind);
        Assert.Null(events[2].Detail);
        Assert.Equal(3, events.Select(e => e.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(1, 20.7)]
    [InlineData(2, 41.4)]
    [InlineData(5, 103.0)]
    [InlineData(10, 207.0)]
    public void Forecast_reproduces_the_measured_capacity_table(int intervalSeconds, double documentedDays)
    {
        var forecast = HistoryForecast.Compute(
            TimeSpan.FromSeconds(intervalSeconds),
            new HistoryOptions { MaxSizeMb = 50 });

        Assert.Equal(86400.0 / intervalSeconds, forecast.RowsPerDay, precision: 6);
        Assert.Equal(29.3, forecast.BytesPerRow);
        Assert.InRange(forecast.MaxDays, documentedDays - 0.6, documentedDays + 0.6);
        Assert.Equal(forecast.MaxDays, forecast.EffectiveRetentionDays, precision: 6);
    }

    [Fact]
    public void Forecast_effective_retention_is_clamped_to_capacity()
    {
        var interval = TimeSpan.FromSeconds(2);

        var auto = HistoryForecast.Compute(interval, new HistoryOptions());
        var requested = HistoryForecast.Compute(interval, new HistoryOptions { RetentionDays = 30 });
        var clamped = HistoryForecast.Compute(interval, new HistoryOptions { RetentionDays = 100 });

        Assert.Equal(auto.MaxDays, auto.EffectiveRetentionDays);
        Assert.Equal(30, requested.EffectiveRetentionDays);
        Assert.Equal(auto.MaxDays, clamped.EffectiveRetentionDays);
        Assert.Equal(100, clamped.ConfiguredRetentionDays);
    }

    [Fact]
    public void History_options_and_forecast_validate_their_inputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoryOptions { MaxSizeMb = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoryOptions { MaxSizeMb = 51 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoryOptions { RetentionDays = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoryOptions { RetentionDays = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoryOptions { BatchCommitSeconds = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => HistoryForecast.Compute(
            TimeSpan.FromMilliseconds(999),
            new HistoryOptions()));
        Assert.Throws<ArgumentNullException>(() => HistoryForecast.Compute(TimeSpan.FromSeconds(1), null!));
    }

    [Fact]
    public async Task Retention_prunes_old_samples_and_events_by_age()
    {
        using var database = new TempDatabase();
        var now = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, time, CancellationToken.None);
        var oldSample = CreateSnapshot(now - TimeSpan.FromDays(40), 10);
        var keptSample = CreateSnapshot(now - TimeSpan.FromDays(20), 20);
        var recentSample = CreateSnapshot(now - TimeSpan.FromDays(1), 30);
        await store.InsertBatchAsync(
            [oldSample, keptSample, recentSample],
            [
                new HistoryEventEntry(now - TimeSpan.FromDays(40), "power_lost", null),
                new HistoryEventEntry(now - TimeSpan.FromDays(20), "power_restored", null),
            ],
            CancellationToken.None);

        var result = await store.EnforceRetentionAsync(
            new HistoryOptions { RetentionDays = 30 },
            TimeSpan.FromSeconds(2),
            CancellationToken.None);

        var stats = await store.GetStatsAsync(CancellationToken.None);
        Assert.Equal(1, result.DeletedSamples);
        Assert.Equal(1, result.DeletedEvents);
        Assert.Equal(2, stats.SampleCount);
        Assert.Equal(1, stats.EventCount);
        Assert.Equal(now - TimeSpan.FromDays(20), stats.OldestSample);
        Assert.Equal(now - TimeSpan.FromDays(1), stats.NewestSample);
    }

    [Fact]
    public async Task Retention_clamps_the_configured_age_to_the_capacity_maximum()
    {
        using var database = new TempDatabase();
        var now = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, time, CancellationToken.None);
        await store.InsertBatchAsync(
            [
                CreateSnapshot(now - TimeSpan.FromDays(45), 10),
                CreateSnapshot(now - TimeSpan.FromDays(1), 20),
            ],
            null,
            CancellationToken.None);

        var result = await store.EnforceRetentionAsync(
            new HistoryOptions { RetentionDays = 100 },
            TimeSpan.FromSeconds(2),
            CancellationToken.None);

        var stats = await store.GetStatsAsync(CancellationToken.None);
        Assert.Equal(1, result.DeletedSamples);
        Assert.Equal(1, stats.SampleCount);
        Assert.Equal(now - TimeSpan.FromDays(1), stats.OldestSample);
    }

    [Fact]
    public async Task Retention_prunes_oldest_samples_when_the_size_cap_is_exceeded()
    {
        using var database = new TempDatabase();
        var now = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, time, CancellationToken.None);
        var samples = new List<UpsSnapshot>(50_000);
        for (var i = 0; i < 50_000; i++)
        {
            samples.Add(CreateSnapshot(now - TimeSpan.FromSeconds(i), i % 100));
        }

        await store.InsertBatchAsync(samples, null, CancellationToken.None);
        var before = await store.GetStatsAsync(CancellationToken.None);
        var capBytes = 1024L * 1024L;
        Assert.True(before.CurrentSizeBytes > capBytes);

        var result = await store.EnforceRetentionAsync(
            new HistoryOptions { MaxSizeMb = 1 },
            TimeSpan.FromSeconds(1),
            CancellationToken.None);

        var after = await store.GetStatsAsync(CancellationToken.None);
        Assert.True(result.DeletedSamples > 0);
        Assert.True(after.SampleCount < before.SampleCount);
        Assert.Equal(after.CurrentSizeBytes, result.CurrentSizeBytes);
        Assert.True(after.CurrentSizeBytes <= capBytes, FormattableString.Invariant($"size={after.CurrentSizeBytes} cap={capBytes} samples={after.SampleCount} before={before.CurrentSizeBytes} deleted={result.DeletedSamples}"));
        Assert.True(after.OldestSample > before.OldestSample, FormattableString.Invariant($"oldest={after.OldestSample} beforeOldest={before.OldestSample}"));
    }

    [Fact]
    public async Task Writer_buffers_samples_and_events_until_flush()
    {
        using var database = new TempDatabase();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero));
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, time, CancellationToken.None);
        await using var writer = new HistoryWriter(
            store,
            new HistoryOptions { BatchCommitSeconds = 30 },
            TimeSpan.FromSeconds(2),
            time);

        writer.Enqueue(CreateSnapshot(time.GetUtcNow(), 42));
        writer.EnqueueEvent("power_lost");
        var before = await store.GetStatsAsync(CancellationToken.None);
        Assert.Equal(0, before.SampleCount);
        Assert.Equal(0, before.EventCount);

        var flushed = await writer.FlushAsync(CancellationToken.None);
        var after = await store.GetStatsAsync(CancellationToken.None);

        Assert.True(flushed);
        Assert.Equal(1, after.SampleCount);
        Assert.Equal(1, after.EventCount);
        Assert.False(await writer.FlushAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Writer_ignores_data_when_history_is_disabled()
    {
        using var database = new TempDatabase();
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None);
        await using var writer = new HistoryWriter(
            store,
            new HistoryOptions { Enabled = false },
            TimeSpan.FromSeconds(2));

        writer.Enqueue(CreateSnapshot(DateTimeOffset.UtcNow, 42));
        writer.EnqueueEvent("power_lost");

        Assert.False(await writer.FlushAsync(CancellationToken.None));
        var stats = await store.GetStatsAsync(CancellationToken.None);
        Assert.Equal(0, stats.SampleCount);
        Assert.Equal(0, stats.EventCount);
    }

    [Fact]
    public async Task Writer_logs_a_warning_when_retention_is_clamped()
    {
        using var database = new TempDatabase();
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None);
        var messages = new List<string>();
        await using var writer = new HistoryWriter(
            store,
            new HistoryOptions { RetentionDays = 100 },
            TimeSpan.FromSeconds(2),
            log: messages.Add);

        Assert.Single(messages);
        Assert.Contains("clamped", messages[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Writer_run_flushes_on_the_batch_commit_interval()
    {
        using var database = new TempDatabase();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero));
        await using var store = await HistoryStore.OpenAsync(database.DatabasePath, time, CancellationToken.None);
        await using var writer = new HistoryWriter(
            store,
            new HistoryOptions { BatchCommitSeconds = 5 },
            TimeSpan.FromSeconds(2),
            time);
        using var cts = new CancellationTokenSource();
        var running = writer.RunAsync(cts.Token);
        writer.Enqueue(CreateSnapshot(time.GetUtcNow(), 42));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        long count;
        while ((count = (await store.GetStatsAsync(CancellationToken.None)).SampleCount) == 0 &&
            DateTime.UtcNow < deadline)
        {
            time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Measured_200k_rows_use_about_28_2_bytes_per_row()
    {
        using var database = new TempDatabase();
        var start = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        await using (var store = await HistoryStore.OpenAsync(database.DatabasePath, CancellationToken.None))
        {
            var samples = new List<UpsSnapshot>(200_000);
            for (var i = 0; i < 200_000; i++)
            {
                samples.Add(CreateSnapshot(start.AddSeconds(i * 2), i % 100));
            }

            await store.InsertBatchAsync(samples, null, CancellationToken.None);
        }

        await using (var connection = await OpenRawAsync(database.DatabasePath))
        {
            await using var vacuum = connection.CreateCommand();
            vacuum.CommandText = "VACUUM;";
            await vacuum.ExecuteNonQueryAsync();
        }

        var bytesPerRow = new FileInfo(database.DatabasePath).Length / 200_000.0;
        Assert.InRange(bytesPerRow, 27.5, 29.0);
    }

    private static async Task<SqliteConnection> OpenRawAsync(string databasePath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString();
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<string> ScalarStringAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return Convert.ToString(result, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static async Task<long> ScalarLongAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static UpsSnapshot CreateSnapshot(DateTimeOffset timestamp, int loadPercent)
    {
        return new UpsSnapshot(
            timestamp,
            237.0,
            0.0,
            237.0,
            loadPercent,
            50.0,
            13.4,
            29.0,
            null,
            null,
            UpsFlags.None,
            UpsStatusTokens.Derive(UpsFlags.None, 237.0, 237.0));
    }

    private sealed class TempDatabase : IDisposable
    {
        public string DatabasePath { get; } = Path.Combine(
            Path.GetTempPath(),
            FormattableString.Invariant($"mecmon-history-test-{Guid.NewGuid():N}.db"));

        public void Dispose()
        {
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                var file = DatabasePath + suffix;
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
        }
    }
}
