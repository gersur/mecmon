using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Mecmon.Core;
using Mecmon.Storage;
using Mecmon.Transport;

namespace Mecmon.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var (remainingArgs, globals) = CliGlobalOptions.Parse(args);
        if (globals.Error is not null)
        {
            Console.Error.WriteLine(globals.Error);
            PrintUsage();
            return 1;
        }

        if (remainingArgs.Length >= 2 &&
            string.Equals(remainingArgs[0], "device", StringComparison.Ordinal) &&
            string.Equals(remainingArgs[1], "probe", StringComparison.Ordinal))
        {
            return await ProbeAsync().ConfigureAwait(false);
        }

        if (remainingArgs.Length >= 2 &&
            string.Equals(remainingArgs[0], "history", StringComparison.Ordinal) &&
            string.Equals(remainingArgs[1], "forecast", StringComparison.Ordinal))
        {
            return await ForecastAsync(remainingArgs[2..]).ConfigureAwait(false);
        }

        if (remainingArgs.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        if (remainingArgs[0] is "--help" or "-h")
        {
            PrintUsage();
            return 0;
        }

        try
        {
            if (remainingArgs[0] == "status")
            {
                return await StatusAsync(remainingArgs[1..], globals).ConfigureAwait(false);
            }

            if (remainingArgs.Length >= 2 &&
                remainingArgs[0] == "device" &&
                remainingArgs[1] == "info")
            {
                return await DeviceInfoAsync(remainingArgs[2..], globals).ConfigureAwait(false);
            }

            if (remainingArgs.Length >= 2 &&
                remainingArgs[0] == "history" &&
                remainingArgs[1] == "stats")
            {
                return await HistoryStatsAsync(remainingArgs[2..], globals).ConfigureAwait(false);
            }

            if (remainingArgs.Length >= 2 &&
                remainingArgs[0] == "history" &&
                remainingArgs[1] == "query")
            {
                return await HistoryQueryAsync(remainingArgs[2..], globals).ConfigureAwait(false);
            }

            if (remainingArgs.Length >= 2 &&
                remainingArgs[0] == "config" &&
                remainingArgs[1] == "get")
            {
                return await ConfigGetAsync(remainingArgs[2..], globals).ConfigureAwait(false);
            }

            if (remainingArgs.Length >= 2 &&
                remainingArgs[0] == "config" &&
                remainingArgs[1] == "set")
            {
                return await ConfigSetAsync(remainingArgs[2..], globals).ConfigureAwait(false);
            }

            if (remainingArgs[0] == "command")
            {
                return await CommandAsync(remainingArgs[1..], globals).ConfigureAwait(false);
            }

            if (remainingArgs[0] == "shutdown")
            {
                return await ShutdownAsync(remainingArgs[1..], globals).ConfigureAwait(false);
            }

            if (remainingArgs[0] == "events")
            {
                return await EventsAsync(remainingArgs[1..], globals).ConfigureAwait(false);
            }

            if (remainingArgs[0] == "notify")
            {
                return await NotifyAsync(remainingArgs[1..], globals).ConfigureAwait(false);
            }

            Console.Error.WriteLine("Unknown command: {0}", remainingArgs[0]);
            PrintUsage();
            return 1;
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine("Error: {0}", ex.Message);
            return 1;
        }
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

    private static async Task<int> StatusAsync(string[] args, CliGlobalOptions globals)
    {
        var json = false;
        if (!TryParseSimpleFlags(args, ref json, out var error))
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        using var client = CreateClient(globals);
        var result = await client.SendAsync(HttpMethod.Get, "/api/v1/status", null).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        if (json)
        {
            Console.WriteLine(result.Body);
            return 0;
        }

        using var document = JsonDocument.Parse(result.Body);
        var root = document.RootElement;
        var connected = root.TryGetProperty("connected", out var connectedElement) &&
            connectedElement.ValueKind == JsonValueKind.True;
        Console.WriteLine(connected ? "UPS: connected" : "UPS: not connected");

        if (root.TryGetProperty("device", out var device) && device.ValueKind == JsonValueKind.Object)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"Device: {StringProperty(device, "path")} ({StringProperty(device, "driverId")} / {StringProperty(device, "driverDisplayName")})"));
            if (device.TryGetProperty("identity", out var identity) && identity.ValueKind == JsonValueKind.Object)
            {
                var firmware = StringProperty(identity, "firmware");
                var model = StringProperty(identity, "model");
                Console.WriteLine(FormattableString.Invariant(
                    $"Identity: firmware={firmware ?? "unknown"}, model={model ?? "unknown"}"));
            }
        }

        if (root.TryGetProperty("sample", out var sample) && sample.ValueKind == JsonValueKind.Object)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"Readings: in={NumberProperty(sample, "inputVoltage")} V out={NumberProperty(sample, "outputVoltage")} V load={NumberProperty(sample, "loadPercent", "0")} % freq={NumberProperty(sample, "frequencyHz")} Hz battery={NumberProperty(sample, "batteryVoltage")} V temp={NumberProperty(sample, "temperatureC")} C"));
            if (sample.TryGetProperty("statusTokens", out var tokens) && tokens.ValueKind == JsonValueKind.Array)
            {
                var values = new List<string>();
                foreach (var token in tokens.EnumerateArray())
                {
                    if (token.GetString() is { } value)
                    {
                        values.Add(value);
                    }
                }

                Console.WriteLine(FormattableString.Invariant($"Status: {string.Join(" ", values)}"));
            }
        }

        var stale = root.TryGetProperty("stale", out var staleElement) && staleElement.ValueKind == JsonValueKind.True;
        if (stale)
        {
            var lastError = StringProperty(root, "lastError");
            Console.WriteLine(lastError is null ? "Stale: yes" : FormattableString.Invariant($"Stale: yes ({lastError})"));
        }

        if (root.TryGetProperty("policy", out var policy) && policy.ValueKind == JsonValueKind.Object)
        {
            var state = StringProperty(policy, "state");
            var deadline = StringProperty(policy, "shutdownDeadline");
            var suffix = deadline is null ? string.Empty : FormattableString.Invariant($" (deadline {deadline})");
            Console.WriteLine(FormattableString.Invariant($"Policy: {state}{suffix}"));
        }

        return 0;
    }

    private static async Task<int> DeviceInfoAsync(string[] args, CliGlobalOptions globals)
    {
        var json = false;
        if (!TryParseSimpleFlags(args, ref json, out var error))
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        _ = json;
        using var client = CreateClient(globals);
        var result = await client.SendAsync(HttpMethod.Get, "/api/v1/device", null).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        Console.WriteLine(result.Body);
        return 0;
    }

    private static async Task<int> HistoryStatsAsync(string[] args, CliGlobalOptions globals)
    {
        var json = false;
        if (!TryParseSimpleFlags(args, ref json, out var error))
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        using var client = CreateClient(globals);
        var result = await client.SendAsync(HttpMethod.Get, "/api/v1/history/stats", null).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        if (json)
        {
            Console.WriteLine(result.Body);
            return 0;
        }

        using var document = JsonDocument.Parse(result.Body);
        var root = document.RootElement;
        Console.WriteLine(FormattableString.Invariant(
            $"Enabled: {BoolProperty(root, "enabled")}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Sample interval: {NumberProperty(root, "sampleIntervalSeconds", "0.###")} s"));
        Console.WriteLine(FormattableString.Invariant(
            $"Bytes per row: {NumberProperty(root, "bytesPerRow", "0.0")}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Rows per day: {NumberProperty(root, "rowsPerDay", "0")}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Data per day: {NumberProperty(root, "dataBytesPerDay", "0.00")} B"));
        Console.WriteLine(FormattableString.Invariant(
            $"Max days: {NumberProperty(root, "maxDays", "0.0")}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Configured retention: {NullableNumberProperty(root, "configuredRetentionDays", "0") ?? "auto"}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Effective retention: {NumberProperty(root, "effectiveRetentionDays", "0.0")} days"));
        Console.WriteLine(FormattableString.Invariant(
            $"Current size: {NumberProperty(root, "currentSizeBytes", "0")} B"));
        Console.WriteLine(FormattableString.Invariant(
            $"Samples: {NumberProperty(root, "sampleCount", "0")}, events: {NumberProperty(root, "eventCount", "0")}"));
        Console.WriteLine(FormattableString.Invariant(
            $"Oldest sample: {StringProperty(root, "oldestSample") ?? "none"}"));
        return 0;
    }

    private static async Task<int> HistoryQueryAsync(string[] args, CliGlobalOptions globals)
    {
        string? from = null;
        string? to = null;
        string? step = null;
        var json = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--json")
            {
                json = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("Missing value for {0}", arg);
                return 1;
            }

            var value = args[++i];
            switch (arg)
            {
                case "--from":
                    from = value;
                    break;
                case "--to":
                    to = value;
                    break;
                case "--step":
                    step = value;
                    break;
                default:
                    Console.Error.WriteLine("Unknown option: {0}", arg);
                    return 1;
            }
        }

        _ = json;
        var query = new List<string>(3);
        if (from is not null)
        {
            query.Add("from=" + Uri.EscapeDataString(from));
        }

        if (to is not null)
        {
            query.Add("to=" + Uri.EscapeDataString(to));
        }

        if (step is not null)
        {
            query.Add("step=" + Uri.EscapeDataString(step));
        }

        var path = "/api/v1/history";
        if (query.Count > 0)
        {
            path += "?" + string.Join('&', query);
        }

        using var client = CreateClient(globals);
        var result = await client.SendAsync(HttpMethod.Get, path, null).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        Console.WriteLine(result.Body);
        return 0;
    }

    private static async Task<int> ConfigGetAsync(string[] args, CliGlobalOptions globals)
    {
        var json = false;
        if (!TryParseSimpleFlags(args, ref json, out var error))
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        _ = json;
        using var client = CreateClient(globals);
        var result = await client.SendAsync(HttpMethod.Get, "/api/v1/config", null).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        Console.WriteLine(result.Body);
        return 0;
    }

    private static async Task<int> ConfigSetAsync(string[] args, CliGlobalOptions globals)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: mecmonctl config set <file|->");
            return 1;
        }

        string json;
        try
        {
            json = args[0] == "-"
                ? await Console.In.ReadToEndAsync().ConfigureAwait(false)
                : await File.ReadAllTextAsync(args[0]).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Cannot read configuration file: {0}", ex.Message);
            return 1;
        }

        using var client = CreateClient(globals);
        var result = await client.SendAsync(HttpMethod.Put, "/api/v1/config", json).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        Console.WriteLine(result.Body);
        return 0;
    }

    private static async Task<int> CommandAsync(string[] args, CliGlobalOptions globals)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: mecmonctl command <id> [--minutes N] [--json]");
            return 1;
        }

        var id = args[0];
        int? minutes = null;
        var json = false;
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--json")
            {
                json = true;
                continue;
            }

            if (arg == "--minutes")
            {
                if (i + 1 >= args.Length || !TryParseInt(args[++i], out var parsed))
                {
                    Console.Error.WriteLine("Invalid value for --minutes");
                    return 1;
                }

                minutes = parsed;
                continue;
            }

            Console.Error.WriteLine("Unknown option: {0}", arg);
            return 1;
        }

        using var client = CreateClient(globals);
        return await ExecuteCommandAsync(client, id, minutes, json).ConfigureAwait(false);
    }

    private static async Task<int> ShutdownAsync(string[] args, CliGlobalOptions globals)
    {
        var json = false;
        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--ups":
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    Console.Error.WriteLine("Unknown option: {0}", arg);
                    return 1;
            }
        }

        using var client = CreateClient(globals);
        return await ExecuteCommandAsync(client, "shutdown_os_and_ups", null, json).ConfigureAwait(false);
    }

    private static async Task<int> ExecuteCommandAsync(
        CliApiClient client,
        string id,
        int? minutes,
        bool json)
    {
        var payload = JsonSerializer.Serialize(
            new CliCommandRequest(id, minutes),
            CliJsonContext.Default.CliCommandRequest);
        var result = await client.SendAsync(HttpMethod.Post, "/api/v1/commands", payload).ConfigureAwait(false);
        if (json)
        {
            Console.WriteLine(result.Body);
            return result.IsSuccess ? 0 : 1;
        }

        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        using var document = JsonDocument.Parse(result.Body);
        var root = document.RootElement;
        var status = StringProperty(root, "status") ?? "ok";
        var reason = StringProperty(root, "reason");
        Console.WriteLine(string.IsNullOrWhiteSpace(reason)
            ? status
            : FormattableString.Invariant($"{status} ({reason})"));
        return 0;
    }

    private static async Task<int> EventsAsync(string[] args, CliGlobalOptions globals)
    {
        int? count = null;
        var json = false;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--json")
            {
                json = true;
                continue;
            }

            if (arg == "--count")
            {
                if (i + 1 >= args.Length ||
                    !TryParseInt(args[++i], out var parsed) ||
                    parsed < 1)
                {
                    Console.Error.WriteLine("Invalid value for --count");
                    return 1;
                }

                count = parsed;
                continue;
            }

            Console.Error.WriteLine("Unknown option: {0}", arg);
            return 1;
        }

        using var client = CreateClient(globals);
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            using var response = await client.OpenEventStreamAsync(cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var result = new CliHttpResult((int)response.StatusCode, false, body);
                Console.Error.WriteLine(CliErrors.Describe(result));
                return 1;
            }

            using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream);
            var received = 0;
            while (!cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    continue;
                }

                var data = line[6..];
                if (json)
                {
                    Console.WriteLine(data);
                }
                else
                {
                    Console.WriteLine(FormatEvent(data));
                }

                received++;
                if (count is { } target && received >= target)
                {
                    break;
                }
            }

            return 0;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return 0;
        }
    }

    private static async Task<int> NotifyAsync(string[] args, CliGlobalOptions globals)
    {
        if (args.Length == 0 || args[0] != "test")
        {
            Console.Error.WriteLine("Usage: mecmonctl notify test [--channel desktop|smtp|webhook|all] [--json]");
            return 1;
        }

        string? channel = null;
        var json = false;
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--json")
            {
                json = true;
                continue;
            }

            if (arg == "--channel")
            {
                if (i + 1 >= args.Length)
                {
                    Console.Error.WriteLine("Missing value for --channel");
                    return 1;
                }

                channel = args[++i];
                continue;
            }

            Console.Error.WriteLine("Unknown option: {0}", arg);
            return 1;
        }

        var payload = JsonSerializer.Serialize(
            new CliTestNotificationRequest(channel),
            CliJsonContext.Default.CliTestNotificationRequest);
        using var client = CreateClient(globals);
        var result = await client.SendAsync(HttpMethod.Post, "/api/v1/notify/test", payload).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Console.Error.WriteLine(CliErrors.Describe(result));
            return 1;
        }

        if (json)
        {
            Console.WriteLine(result.Body);
            return 0;
        }

        using var document = JsonDocument.Parse(result.Body);
        var root = document.RootElement;
        var ok = root.TryGetProperty("ok", out var okElement) && okElement.ValueKind == JsonValueKind.True;
        if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in results.EnumerateArray())
            {
                var name = StringProperty(item, "channel") ?? "notification";
                var success = item.TryGetProperty("success", out var successElement) &&
                    successElement.ValueKind == JsonValueKind.True;
                var error = StringProperty(item, "error");
                if (success)
                {
                    Console.WriteLine(FormattableString.Invariant($"{name}: ok"));
                }
                else
                {
                    Console.Error.WriteLine(error is null
                        ? FormattableString.Invariant($"{name}: failed")
                        : FormattableString.Invariant($"{name}: failed ({error})"));
                }
            }
        }

        if (!ok)
        {
            var error = StringProperty(root, "error");
            if (error is not null)
            {
                Console.Error.WriteLine(error);
            }

            return 1;
        }

        Console.WriteLine("ok");
        return 0;
    }

    private static string FormatEvent(string data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            var timestamp = StringProperty(root, "timestamp") ?? string.Empty;
            var kind = StringProperty(root, "kind") ?? "event";
            var detail = StringProperty(root, "detail");
            var duration = NullableNumberProperty(root, "durationSeconds", "0.###");
            var parts = new List<string>(3) { timestamp, kind };
            if (detail is not null)
            {
                parts.Add(detail);
            }

            if (duration is not null)
            {
                parts.Add(FormattableString.Invariant($"duration={duration}s"));
            }

            return string.Join(' ', parts);
        }
        catch (JsonException)
        {
            return data;
        }
    }

    private static CliApiClient CreateClient(CliGlobalOptions globals)
    {
        var connection = CliConnectionResolver.Resolve(globals);
        return CliApiClient.Create(connection);
    }

    private static bool TryParseSimpleFlags(string[] args, ref bool json, out string? error)
    {
        error = null;
        foreach (var arg in args)
        {
            if (arg == "--json")
            {
                json = true;
                continue;
            }

            error = FormattableString.Invariant($"Unknown option: {arg}");
            return false;
        }

        return true;
    }

    private static string? StringProperty(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.String)
        {
            return property.GetString();
        }

        return null;
    }

    private static bool BoolProperty(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.True;
    }

    private static string NumberProperty(JsonElement element, string name, string format = "F1")
    {
        return NullableNumberProperty(element, name, format) ?? "n/a";
    }

    private static string? NullableNumberProperty(JsonElement element, string name, string format = "F1")
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number)
        {
            return property.GetDouble().ToString(format, CultureInfo.InvariantCulture);
        }

        return null;
    }

    private static bool TryParseInt(string value, out int result)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: mecmonctl device probe");
        Console.WriteLine("       mecmonctl device info");
        Console.WriteLine("       mecmonctl status [--json]");
        Console.WriteLine("       mecmonctl history forecast [--interval seconds] [--max-size-mb mb] [--retention-days days] [--db path]");
        Console.WriteLine("       mecmonctl history stats [--json]");
        Console.WriteLine("       mecmonctl history query [--from time] [--to time] [--step duration]");
        Console.WriteLine("       mecmonctl config get");
        Console.WriteLine("       mecmonctl config set <file|->");
        Console.WriteLine("       mecmonctl command <id> [--minutes N] [--json]");
        Console.WriteLine("       mecmonctl shutdown [--ups] [--json]");
        Console.WriteLine("       mecmonctl events [--count N] [--json]");
        Console.WriteLine("       mecmonctl notify test [--channel desktop|smtp|webhook|all] [--json]");
        Console.WriteLine("Global options: [--url url] [--socket path] [--token token] [--config path]");
    }
}
