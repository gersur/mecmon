using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Mecmon.Core;
using Mecmon.Storage;
using Mecmon.Transport;

namespace Mecmon.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 2 &&
            string.Equals(args[0], "device", StringComparison.Ordinal) &&
            string.Equals(args[1], "probe", StringComparison.Ordinal))
        {
            return await ProbeAsync().ConfigureAwait(false);
        }

        if (args.Length >= 2 &&
            string.Equals(args[0], "history", StringComparison.Ordinal) &&
            string.Equals(args[1], "forecast", StringComparison.Ordinal))
        {
            return await ForecastAsync(args[2..]).ConfigureAwait(false);
        }

        Console.WriteLine("Usage: mecmonctl device probe");
        Console.WriteLine("       mecmonctl history forecast [--interval seconds] [--max-size-mb mb] [--retention-days days] [--db path]");
        return 1;
    }

    private static async Task<int> ProbeAsync()
    {
        var discovery = new DeviceDiscovery(
            DriverRegistry.Default.Factories,
            DeviceEnumerators.CreateDefault(),
            new PlatformTransportFactory(),
            message => Console.WriteLine("log: {0}", message));

        try
        {
            var sessions = await discovery.DiscoverAsync().ConfigureAwait(false);
            if (sessions.Count == 0)
            {
                Console.WriteLine("No supported UPS found.");
                return 1;
            }

            var failed = false;
            foreach (var session in sessions)
            {
                try
                {
                    var sampler = new UpsSampler(session.Driver);
                    var state = await sampler.PollOnceAsync().ConfigureAwait(false);
                    if (state.Latest is not { } snapshot)
                    {
                        Console.WriteLine(FormattableString.Invariant(
                            $"Device {session.Device.Path}: status read failed: {state.LastError}"));
                        failed = true;
                        continue;
                    }

                    var identity = session.Driver.Identity;
                    Console.WriteLine(FormattableString.Invariant($"Device: {session.Device.Path}"));
                    Console.WriteLine(FormattableString.Invariant($"Driver: {session.Factory.DriverId}"));
                    Console.WriteLine(FormattableString.Invariant($"Firmware: {identity.Firmware ?? "unknown"}"));
                    Console.WriteLine(FormattableString.Invariant(
                        $"Input: {snapshot.InputVoltage:F1} V, Output: {snapshot.OutputVoltage:F1} V, Load: {snapshot.LoadPercent} %, Frequency: {snapshot.FrequencyHz:F1} Hz, Battery: {snapshot.BatteryVoltage:F1} V, Temp: {snapshot.TemperatureC:F1} C"));
                    Console.WriteLine(FormattableString.Invariant($"Status: {string.Join(' ', snapshot.StatusTokens)}"));
                }
                finally
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                }
            }

            return failed ? 1 : 0;
        }
        catch (Exception ex) when (ex is UpsTransportException or UpsProtocolException or NotSupportedException)
        {
            Console.WriteLine("Probe failed: {0}", ex.Message);
            return 1;
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The CLI reports forecast failures as a non-zero exit code.")]
    private static async Task<int> ForecastAsync(string[] args)
    {
        var intervalSeconds = 2;
        var maxSizeMb = HistoryOptions.MaxAllowedSizeMb;
        int? retentionDays = null;
        string? databasePath = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (i + 1 >= args.Length)
            {
                Console.WriteLine("Missing value for {0}", arg);
                return 1;
            }

            var value = args[++i];
            switch (arg)
            {
                case "--interval":
                case "--interval-seconds":
                    if (!TryParseInt(value, out intervalSeconds) || intervalSeconds < 1)
                    {
                        Console.WriteLine("Invalid sample interval: {0}", value);
                        return 1;
                    }

                    break;

                case "--max-size-mb":
                    if (!TryParseInt(value, out maxSizeMb))
                    {
                        Console.WriteLine("Invalid max size: {0}", value);
                        return 1;
                    }

                    break;

                case "--retention-days":
                    if (!TryParseInt(value, out var days) || days < 1)
                    {
                        Console.WriteLine("Invalid retention days: {0}", value);
                        return 1;
                    }

                    retentionDays = days;
                    break;

                case "--db":
                    databasePath = value;
                    break;

                default:
                    Console.WriteLine("Unknown option: {0}", arg);
                    return 1;
            }
        }

        var options = new HistoryOptions
        {
            MaxSizeMb = maxSizeMb,
            RetentionDays = retentionDays,
        };

        HistoryForecast forecast;
        try
        {
            forecast = HistoryForecast.Compute(TimeSpan.FromSeconds(intervalSeconds), options);
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine("Invalid forecast options: {0}", ex.Message);
            return 1;
        }

        HistoryStats? stats = null;
        try
        {
            if (databasePath is not null)
            {
                await using var store = await HistoryStore.OpenAsync(databasePath).ConfigureAwait(false);
                stats = await store.GetStatsAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Console.WriteLine("History database failed: {0}", ex.Message);
            return 1;
        }

        var configuredRetention = forecast.ConfiguredRetentionDays is { } configured
            ? FormattableString.Invariant($"{configured} days")
            : "auto";
        var oldestSample = stats?.OldestSample is { } oldest
            ? oldest.ToString("O", CultureInfo.InvariantCulture)
            : "none";

        Console.WriteLine(FormattableString.Invariant(
            $"Sample interval: {forecast.SampleInterval.TotalSeconds:0.###} s"));
        Console.WriteLine(FormattableString.Invariant($"Bytes per row: {forecast.BytesPerRow:0.0}"));
        Console.WriteLine(FormattableString.Invariant($"Rows per day: {forecast.RowsPerDay:0}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Data per day: {forecast.DataBytesPerDay / 1_000_000.0:0.00} MB"));
        Console.WriteLine(FormattableString.Invariant(
            $"Max days at {forecast.MaxSizeMb} MiB: {forecast.MaxDays:0.0}"));
        Console.WriteLine(FormattableString.Invariant($"Configured retention: {configuredRetention}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Effective retention: {forecast.EffectiveRetentionDays:0.0} days"));
        Console.WriteLine(FormattableString.Invariant(
            $"Current size: {stats?.CurrentSizeBytes ?? 0} B"));
        Console.WriteLine(FormattableString.Invariant($"Oldest sample: {oldestSample}"));
        return 0;
    }

    private static bool TryParseInt(string value, out int result)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }
}
