using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Sockets;
using Mecmon.Core;
using Mecmon.Platform;
using Mecmon.Storage;
using Mecmon.Transport;

namespace Mecmon.Daemon;

public sealed class DaemonHost
{
    private readonly IPaths _paths;
    private readonly string _configPath;
    private readonly TimeProvider _timeProvider;
    private readonly TextWriter _logWriter;
    private readonly ISystemPower _systemPower;
    private readonly ISystemdNotifier _systemdNotifier;
    private MecmonLogger _logger = null!;
    private MecmonConfig _config = new();
    private string? _lastConfigText;
    private HistoryStore? _store;
    private HistoryWriter? _writer;
    private bool _waitingForDeviceLogged;

    public DaemonHost(
        IPaths paths,
        string? configPath = null,
        TimeProvider? timeProvider = null,
        TextWriter? logWriter = null,
        ISystemPower? systemPower = null,
        ISystemdNotifier? systemdNotifier = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _configPath = configPath ?? paths.ConfigFile;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logWriter = logWriter ?? Console.Out;
        _systemPower = systemPower ?? new PlatformSystemPower();
        _systemdNotifier = systemdNotifier ?? new SystemdNotifier();
    }

    public string ConfigPath => _configPath;

    public MecmonConfig CurrentConfig => _config;

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The daemon host logs fatal errors and returns a non-zero exit code.")]
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        _logger = new MecmonLogger(_logWriter, LogLevel.Info, _timeProvider);
        try
        {
            LoadInitialConfig();
            _logger.MinimumLevel = _config.Log.Level;
            _logger.Info(FormattableString.Invariant(
                $"mecmond starting: config={_configPath}, data={_paths.DataDirectory}"));

            _ = Directory.CreateDirectory(_paths.DataDirectory);
            await using var store = await HistoryStore.OpenAsync(_paths.DatabaseFile, _timeProvider, ct)
                .ConfigureAwait(false);
            _store = store;
            _writer = CreateWriter();

            var ready = false;
            try
            {
                await TryNotifyAsync(_systemdNotifier.NotifyReadyAsync, "READY=1", ct).ConfigureAwait(false);
                ready = true;
                await RunLoopAsync(ct).ConfigureAwait(false);
                return 0;
            }
            finally
            {
                await DisposeWriterAsync().ConfigureAwait(false);
                if (ready)
                {
                    await TryNotifyAsync(_systemdNotifier.NotifyStoppingAsync, "STOPPING=1", CancellationToken.None)
                        .ConfigureAwait(false);
                }

                _logger.Info("mecmond stopped.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 0;
        }
        catch (ConfigLoadException ex)
        {
            _logger.Error(FormattableString.Invariant($"Configuration error: {ex.Message}"));
            return 1;
        }
        catch (ConfigValidationException ex)
        {
            _logger.Error(FormattableString.Invariant($"Configuration error: {ex.Message}"));
            return 1;
        }
        catch (Exception ex)
        {
            _logger.Error(FormattableString.Invariant($"Fatal error: {ex}"));
            return 1;
        }
    }

    private void LoadInitialConfig()
    {
        if (!File.Exists(_configPath))
        {
            _config = new MecmonConfig();
            _lastConfigText = null;
            _logger.Info(FormattableString.Invariant(
                $"Configuration file '{_configPath}' not found; using defaults."));
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(_configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigLoadException(
                FormattableString.Invariant($"Cannot read configuration '{_configPath}': {ex.Message}"),
                ex);
        }

        _lastConfigText = text;
        _config = ConfigJson.Deserialize(text);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            _ = await ReloadConfigIfNeededAsync().ConfigureAwait(false);
            var session = await DiscoverSingleAsync(ct).ConfigureAwait(false);
            if (session is null)
            {
                if (!_waitingForDeviceLogged)
                {
                    _logger.Info(FormattableString.Invariant(
                        $"No supported UPS found; retrying every {_config.Device.DiscoveryIntervalSeconds} s."));
                    _waitingForDeviceLogged = true;
                }

                await DelayAsync(TimeSpan.FromSeconds(_config.Device.DiscoveryIntervalSeconds), ct)
                    .ConfigureAwait(false);
                continue;
            }

            _waitingForDeviceLogged = false;
            try
            {
                await MonitorSessionAsync(session, ct).ConfigureAwait(false);
            }
            finally
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<DeviceSession?> DiscoverSingleAsync(CancellationToken ct)
    {
        var deviceConfig = _config.Device;
        IDeviceEnumerator enumerator;
        ITransportFactory transportFactory;
        switch (deviceConfig.Transport)
        {
            case DeviceTransportMode.Auto:
            case DeviceTransportMode.Usb:
                enumerator = DeviceEnumerators.CreateDefault();
                transportFactory = new PlatformTransportFactory();
                break;
            case DeviceTransportMode.Fake:
                enumerator = new FakeDeviceEnumerator([FakeDeviceSupport.Descriptor]);
                transportFactory = new FakeUpsTransportFactory();
                break;
            case DeviceTransportMode.Serial:
                throw new NotSupportedException("The serial transport is not available in this version.");
            default:
                throw new InvalidOperationException(
                    FormattableString.Invariant($"Unsupported device transport '{deviceConfig.Transport}'."));
        }

        var vendorId = ushort.Parse(deviceConfig.VendorId, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var productId = ushort.Parse(deviceConfig.ProductId, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var filtered = new FilteringDeviceEnumerator(enumerator, vendorId, productId);
        var discovery = new DeviceDiscovery(
            DriverRegistry.Default.Factories,
            filtered,
            transportFactory,
            message => _logger.Debug(message));

        var sessions = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        if (sessions.Count == 0)
        {
            return null;
        }

        var first = sessions[0];
        for (var i = 1; i < sessions.Count; i++)
        {
            await sessions[i].DisposeAsync().ConfigureAwait(false);
            _logger.Warning("Multiple UPS devices found; monitoring the first one.");
        }

        return first;
    }

    private async Task MonitorSessionAsync(DeviceSession session, CancellationToken ct)
    {
        var sampler = new UpsSampler(
            session.Driver,
            TimeSpan.FromSeconds(_config.Device.SampleIntervalSeconds),
            _timeProvider);
        var policy = new ShutdownPolicy(
            _config.Shutdown,
            session.Driver.Capabilities.OutputOffDelays,
            _timeProvider);

        _logger.Info(FormattableString.Invariant(
            $"Monitoring UPS {session.Device.Path} with driver '{session.Factory.DriverId}' (sample every {_config.Device.SampleIntervalSeconds} s)."));

        DateTimeOffset? shutdownCommitAt = null;
        var stalePolls = 0;

        while (!ct.IsCancellationRequested)
        {
            var deviceChanged = await ReloadConfigIfNeededAsync().ConfigureAwait(false);
            if (deviceChanged)
            {
                _logger.Info("Device configuration changed; rediscovering UPS.");
                return;
            }

            if (policy.State == PolicyState.OnMains && policy.Options != _config.Shutdown)
            {
                policy = new ShutdownPolicy(
                    _config.Shutdown,
                    session.Driver.Capabilities.OutputOffDelays,
                    _timeProvider);
                shutdownCommitAt = null;
                _logger.Info("Shutdown policy configuration applied.");
            }

            var state = await sampler.PollOnceAsync(ct).ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow();
            if (!state.IsStale && state.Latest is { } latest)
            {
                _writer?.Enqueue(latest);
                stalePolls = 0;
                _logger.Debug(FormattableString.Invariant(
                    $"sample: in={latest.InputVoltage:F1}V out={latest.OutputVoltage:F1}V load={latest.LoadPercent}% batt={latest.BatteryVoltage:F1}V status={string.Join(' ', latest.StatusTokens)}"));
            }
            else if (state.IsStale)
            {
                stalePolls++;
                if (state.LastError is not null && stalePolls == 1)
                {
                    _logger.Warning(FormattableString.Invariant($"UPS poll failed: {state.LastError}"));
                }
            }

            var update = policy.Observe(state);
            await ProcessPolicyUpdateAsync(update, session, ct).ConfigureAwait(false);

            if (policy.State == PolicyState.ShuttingDown && !policy.ShutdownCommitted)
            {
                if (shutdownCommitAt is null)
                {
                    shutdownCommitAt = now + TimeSpan.FromSeconds(_config.Device.SampleIntervalSeconds);
                    _logger.Warning("Shutdown is scheduled; waiting for the next sample before issuing it.");
                }
                else if (now >= shutdownCommitAt)
                {
                    var commit = policy.CommitShutdown();
                    await ProcessPolicyUpdateAsync(commit, session, ct).ConfigureAwait(false);
                    shutdownCommitAt = null;
                }
            }
            else if (policy.State != PolicyState.ShuttingDown)
            {
                shutdownCommitAt = null;
            }

            if (policy.State == PolicyState.OnMains && stalePolls >= Math.Max(3, _config.Device.DiscoveryIntervalSeconds))
            {
                _logger.Warning("UPS is no longer responding; rediscovering.");
                return;
            }

            await DelayAsync(TimeSpan.FromSeconds(_config.Device.SampleIntervalSeconds), ct).ConfigureAwait(false);
        }
    }

    private async Task ProcessPolicyUpdateAsync(
        PolicyUpdate update,
        DeviceSession session,
        CancellationToken ct)
    {
        for (var i = 0; i < update.Events.Count; i++)
        {
            var policyEvent = update.Events[i];
            var detail = FormatEventDetail(policyEvent);
            LogPolicyEvent(policyEvent, detail);
            _writer?.EnqueueEvent(policyEvent.Kind.WireName(), detail, policyEvent.Timestamp);
        }

        for (var i = 0; i < update.Actions.Count; i++)
        {
            var action = update.Actions[i];
            switch (action.Kind)
            {
                case PolicyActionKind.UpsOutputOff:
                    await ExecuteUpsOutputOffAsync(action, session, ct).ConfigureAwait(false);
                    break;
                case PolicyActionKind.OsShutdown:
                    await ExecuteOsShutdownAsync(ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    private async Task ExecuteUpsOutputOffAsync(
        PolicyAction action,
        DeviceSession session,
        CancellationToken ct)
    {
        if (action.Command is not { } command)
        {
            _logger.Warning("UPS output-off action has no command; skipping.");
            return;
        }

        var delay = command.Delay?.Id ?? "default";
        _logger.Warning(FormattableString.Invariant($"sending UPS output-off command (delay {delay})."));
        try
        {
            var result = await session.Driver.ExecuteAsync(command, ct).ConfigureAwait(false);
            if (result.Status == CommandResultStatus.Ok)
            {
                _logger.Info("UPS output-off command accepted.");
            }
            else
            {
                var reason = string.IsNullOrWhiteSpace(result.Reason)
                    ? result.Status.ToString()
                    : FormattableString.Invariant($"{result.Status}: {result.Reason}");
                _logger.Error(FormattableString.Invariant($"UPS output-off command failed: {reason}"));
            }
        }
        catch (Exception ex) when (ex is UpsTransportException or UpsProtocolException or NotSupportedException or IOException or InvalidOperationException)
        {
            _logger.Error(FormattableString.Invariant($"UPS output-off command failed: {ex.Message}"));
        }
    }

    private async Task ExecuteOsShutdownAsync(CancellationToken ct)
    {
        _logger.Warning("issuing OS shutdown.");
        var requested = await _systemPower.RequestShutdownAsync(ct).ConfigureAwait(false);
        if (requested)
        {
            _logger.Info("OS shutdown requested.");
        }
        else
        {
            _logger.Error("OS shutdown request failed.");
        }
    }

    private void LogPolicyEvent(PolicyEvent policyEvent, string? detail)
    {
        var suffix = detail is null ? string.Empty : FormattableString.Invariant($" ({detail})");
        var message = FormattableString.Invariant($"event {policyEvent.Kind.WireName()}{suffix}");
        switch (policyEvent.Kind)
        {
            case PolicyEventKind.PowerLost:
            case PolicyEventKind.BatteryLow:
            case PolicyEventKind.ShutdownScheduled:
            case PolicyEventKind.ShutdownStarted:
            case PolicyEventKind.UpsFault:
                _logger.Warning(message);
                break;
            default:
                _logger.Info(message);
                break;
        }
    }

    private static string? FormatEventDetail(PolicyEvent policyEvent)
    {
        var parts = new List<string>(2);
        if (policyEvent.Detail is not null)
        {
            parts.Add(policyEvent.Detail);
        }

        if (policyEvent.Duration is { } duration)
        {
            parts.Add(FormattableString.Invariant($"duration={duration.TotalSeconds:0.###}s"));
        }

        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private async Task<bool> ReloadConfigIfNeededAsync()
    {
        string text;
        try
        {
            if (!File.Exists(_configPath))
            {
                return false;
            }

            text = File.ReadAllText(_configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(FormattableString.Invariant($"Cannot read configuration '{_configPath}': {ex.Message}"));
            return false;
        }

        if (string.Equals(text, _lastConfigText, StringComparison.Ordinal))
        {
            return false;
        }

        _lastConfigText = text;
        MecmonConfig next;
        try
        {
            next = ConfigJson.Deserialize(text);
        }
        catch (Exception ex) when (ex is ConfigLoadException or ConfigValidationException)
        {
            _logger.Error(FormattableString.Invariant($"Configuration reload failed: {ex.Message}"));
            return false;
        }

        var previous = _config;
        _config = next;
        _logger.MinimumLevel = next.Log.Level;
        _logger.Info("Configuration reloaded.");

        if (_writer is not null &&
            (previous.History != next.History ||
             previous.Device.SampleIntervalSeconds != next.Device.SampleIntervalSeconds))
        {
            var replacement = CreateWriter();
            await _writer.DisposeAsync().ConfigureAwait(false);
            _writer = replacement;
        }

        return previous.Device.Transport != next.Device.Transport ||
            !string.Equals(previous.Device.VendorId, next.Device.VendorId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.Device.ProductId, next.Device.ProductId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.Device.SerialPort, next.Device.SerialPort, StringComparison.Ordinal);
    }

    private HistoryWriter CreateWriter()
    {
        var store = _store ?? throw new InvalidOperationException("The history store is not open.");
        return new HistoryWriter(
            store,
            _config.History,
            TimeSpan.FromSeconds(_config.Device.SampleIntervalSeconds),
            _timeProvider,
            message => _logger.Warning(message));
    }

    private async ValueTask DisposeWriterAsync()
    {
        if (_writer is null)
        {
            return;
        }

        var writer = _writer;
        _writer = null;
        await writer.DisposeAsync().ConfigureAwait(false);
    }

    private async ValueTask TryNotifyAsync(
        Func<CancellationToken, ValueTask> notify,
        string state,
        CancellationToken ct)
    {
        try
        {
            await notify(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException or InvalidOperationException or ArgumentException)
        {
            _logger.Warning(FormattableString.Invariant($"sd_notify {state} failed: {ex.Message}"));
        }
    }

    private async Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        await Task.Delay(delay, _timeProvider, ct).ConfigureAwait(false);
    }
}
