using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Mecmon.Api;
using Mecmon.Core;
using Mecmon.Logging;
using Mecmon.Notify;
using Mecmon.Platform;
using Mecmon.Storage;
using Mecmon.Transport;

namespace Mecmon.Daemon;

public sealed class DaemonHost : IApiBackend, IDisposable
{
    private readonly IPaths _paths;
    private readonly string _configPath;
    private readonly TimeProvider _timeProvider;
    private readonly TextWriter _logWriter;
    private readonly ISystemPower _systemPower;
    private readonly ISystemdNotifier _systemdNotifier;
    private readonly IUserNotifier? _externalUserNotifier;
    private readonly string? _webRoot;
    private readonly SemaphoreSlim _configGate = new(1, 1);
    private readonly SemaphoreSlim _apiGate = new(1, 1);
    private readonly ApiEventHub _eventHub = new();
    private readonly object _runtimeGate = new();
    private readonly object _writerGate = new();
    private MecmonLogger _logger = null!;
    private MecmonConfig _config = new();
    private string? _lastConfigText;
    private HistoryStore? _store;
    private HistoryWriter? _writer;
    private CancellationTokenSource? _writerCts;
    private Task? _writerTask;
    private IUserNotifier? _userNotifier;
    private NotificationService? _notifications;
    private CancellationTokenSource? _notificationCts;
    private Task? _notificationTask;
    private LogForwardingService? _logForwarding;
    private CancellationTokenSource? _logForwardingCts;
    private Task? _logForwardingTask;
    private ApiHost? _apiHost;
    private DeviceSession? _activeSession;
    private SamplerState _samplerState = new(null, false, null);
    private PolicyStatusSnapshot _policyStatus;
    private bool _waitingForDeviceLogged;
    private volatile bool _pendingDeviceRediscover;
    private volatile bool _stopping;

    public DaemonHost(
        IPaths paths,
        string? configPath = null,
        TimeProvider? timeProvider = null,
        TextWriter? logWriter = null,
        ISystemPower? systemPower = null,
        ISystemdNotifier? systemdNotifier = null,
        IUserNotifier? userNotifier = null,
        string? webRoot = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _configPath = configPath ?? paths.ConfigFile;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logWriter = logWriter ?? Console.Out;
        _systemPower = systemPower ?? new PlatformSystemPower();
        _systemdNotifier = systemdNotifier ?? new SystemdNotifier();
        _externalUserNotifier = userNotifier;
        _webRoot = webRoot;
        _policyStatus = new PolicyStatusSnapshot(
            PolicyState.OnMains,
            _timeProvider.GetUtcNow(),
            null,
            null,
            null,
            false);
    }

    public string ConfigPath => _configPath;

    public MecmonConfig CurrentConfig => Volatile.Read(ref _config);

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The daemon host logs fatal errors and returns a non-zero exit code.")]
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        _logger = new MecmonLogger(_logWriter, LogLevel.Info, _timeProvider);
        _userNotifier = _externalUserNotifier ?? new LoggingUserNotifier(message => _logger.Info(message));
        _stopping = false;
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
            StartWriter();
            StartNotifications();
            StartLogForwarding();

            var ready = false;
            try
            {
                await StartApiAsync(CurrentConfig, ct).ConfigureAwait(false);
                await TryNotifyAsync(_systemdNotifier.NotifyReadyAsync, "READY=1", ct).ConfigureAwait(false);
                ready = true;
                await RunLoopAsync(ct).ConfigureAwait(false);
                return 0;
            }
            finally
            {
                _stopping = true;
                await StopApiAsync(CancellationToken.None).ConfigureAwait(false);
                await StopNotificationsAsync().ConfigureAwait(false);
                await StopLogForwardingAsync().ConfigureAwait(false);
                await StopWriterAsync().ConfigureAwait(false);
                _store = null;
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

    public ApiStatusResponse GetStatus()
    {
        DeviceSession? session;
        SamplerState sampler;
        PolicyStatusSnapshot policy;
        lock (_runtimeGate)
        {
            session = _activeSession;
            sampler = _samplerState;
            policy = _policyStatus;
        }

        ApiDeviceInfo? device = null;
        if (session is not null)
        {
            try
            {
                device = ApiMapping.ToDeviceInfo(session);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var connected = session is not null;
        var sample = connected && sampler.Latest is { } latest
            ? ApiMapping.ToSnapshot(latest)
            : null;
        return new ApiStatusResponse(
            _timeProvider.GetUtcNow(),
            connected,
            device,
            sample,
            sampler.IsStale,
            sampler.LastError,
            new ApiPolicyStatus(
                ApiMapping.PolicyStateName(policy.State),
                policy.StateSince,
                policy.OutageStartedAt,
                policy.ShutdownDeadline,
                policy.ShutdownScheduledAt,
                policy.ShutdownCommitted));
    }

    public MecmonConfig GetConfig()
    {
        return CurrentConfig;
    }

    public async Task<MecmonConfig> UpdateConfigAsync(MecmonConfig config, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        var previousConfig = CurrentConfig;
        var text = ConfigJson.Serialize(config);
        var directory = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        UnixFileMode? existingMode = null;
        if (!OperatingSystem.IsWindows() && File.Exists(_configPath))
        {
            try
            {
                existingMode = File.GetUnixFileMode(_configPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var tempPath = FormattableString.Invariant($"{_configPath}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(tempPath, text, ct).ConfigureAwait(false);
            if (existingMode is { } mode && !OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(tempPath, mode);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            File.Move(tempPath, _configPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        await _configGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var previous = CurrentConfig;
            _lastConfigText = text;
            Volatile.Write(ref _config, config);
            await ApplyConfigChangeAsync(previous, config).ConfigureAwait(false);
        }
        finally
        {
            _configGate.Release();
        }

        if (!string.Equals(ConfigJson.Serialize(previousConfig), text, StringComparison.Ordinal))
        {
            RecordAuditEvent("config_changed", "configuration updated");
        }

        return config;
    }

    public async Task<ApiHistoryResponse> QueryHistoryAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        TimeSpan? stepInterval,
        CancellationToken ct)
    {
        var store = _store ?? throw new InvalidOperationException("The history store is not open.");
        var samples = await store.QuerySamplesAsync(fromTime, toTime, ct).ConfigureAwait(false);
        var aggregated = HistoryAggregation.Aggregate(samples, stepInterval);
        return new ApiHistoryResponse(fromTime, toTime, stepInterval?.TotalSeconds, aggregated);
    }

    public async Task<ApiHistoryEventsResponse> QueryEventsAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        string? search,
        string? severity,
        string? moduleFilter,
        string sortBy,
        bool descending,
        int offset,
        int limit,
        CancellationToken ct)
    {
        var store = _store ?? throw new InvalidOperationException("The history store is not open.");
        var page = await store.QueryEventsPageAsync(
            new HistoryEventQuery(
                fromTime,
                toTime,
                search,
                severity,
                moduleFilter,
                sortBy,
                descending,
                offset,
                limit),
            ct).ConfigureAwait(false);
        var mapped = new ApiHistoryEvent[page.Events.Count];
        for (var i = 0; i < page.Events.Count; i++)
        {
            var item = page.Events[i];
            mapped[i] = new ApiHistoryEvent(item.Id, item.Timestamp, item.Kind, item.Detail);
        }

        return new ApiHistoryEventsResponse(
            fromTime,
            toTime,
            page.TotalCount,
            offset,
            limit,
            offset + mapped.Length < page.TotalCount,
            mapped);
    }

    public async Task<ApiHistoryStatsResponse> GetHistoryStatsAsync(CancellationToken ct)
    {
        var store = _store ?? throw new InvalidOperationException("The history store is not open.");
        var config = CurrentConfig;
        var stats = await store.GetStatsAsync(ct).ConfigureAwait(false);
        var forecast = HistoryForecast.Compute(
            TimeSpan.FromSeconds(config.Device.SampleIntervalSeconds),
            config.History);
        return new ApiHistoryStatsResponse(
            config.History.Enabled,
            forecast.SampleInterval.TotalSeconds,
            forecast.BytesPerRow,
            forecast.RowsPerDay,
            forecast.DataBytesPerDay,
            forecast.MaxDays,
            forecast.MaxSizeMb,
            forecast.ConfiguredRetentionDays,
            forecast.EffectiveRetentionDays,
            stats.CurrentSizeBytes,
            stats.SampleCount,
            stats.OldestSample,
            stats.NewestSample,
            stats.EventCount);
    }

    public async Task<ApiCommandResponse> ExecuteCommandAsync(ApiResolvedCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        DeviceSession? session;
        lock (_runtimeGate)
        {
            session = _activeSession;
        }

        if (session is null)
        {
            RecordAuditEvent("command_executed", FormattableString.Invariant($"{command.Id}: unavailable"));
            return new ApiCommandResponse(command.Id, "unavailable", "No UPS device is connected.");
        }

        ApiCommandResponse response;
        if (command.ShutdownOsAndUps)
        {
            response = await ExecuteManualShutdownAsync(session, ct).ConfigureAwait(false);
        }
        else if (command.Command is not { } upsCommand)
        {
            response = new ApiCommandResponse(command.Id, "failed", "Command has no UPS operation.");
        }
        else
        {
            var result = await ExecuteDriverCommandAsync(session.Driver, upsCommand, ct).ConfigureAwait(false);
            response = ToApiCommandResponse(command.Id, result);
        }

        var detail = string.IsNullOrWhiteSpace(response.Reason)
            ? FormattableString.Invariant($"{response.Id}: {response.Status}")
            : FormattableString.Invariant($"{response.Id}: {response.Status} ({response.Reason})");
        RecordAuditEvent("command_executed", detail);
        return response;
    }

    public async Task<ApiTestNotificationResponse> SendTestNotificationAsync(string? channel, CancellationToken ct)
    {
        var notifications = _notifications ??
            throw new InvalidOperationException("The notification service is not running.");
        var result = await notifications.SendTestAsync(channel, ct).ConfigureAwait(false);
        var results = new ApiNotificationChannelResult[result.Results.Length];
        for (var i = 0; i < result.Results.Length; i++)
        {
            var item = result.Results[i];
            results[i] = new ApiNotificationChannelResult(item.Channel, item.Success, item.Error);
        }

        return new ApiTestNotificationResponse(result.Success, result.Error, results);
    }

    public IApiEventSubscription SubscribeEvents()
    {
        return _eventHub.Subscribe();
    }

    public Task RecordApiAuditAsync(string kind, string detail, CancellationToken ct = default)
    {
        RecordAuditEvent(kind, detail);
        return Task.CompletedTask;
    }

    private void RecordAuditEvent(string kind, string? detail)
    {
        var now = _timeProvider.GetUtcNow();
        EnqueueEvent(kind, detail, now);
        _eventHub.Publish(new ApiEvent(now, kind, detail, null));
        _logger.Info(FormattableString.Invariant($"audit {kind}: {detail}"));
        var label = LogEventCatalog.Label(kind);
        var message = string.IsNullOrWhiteSpace(detail) ? label : FormattableString.Invariant($"{label}: {detail}");
        _logForwarding?.Enqueue(new LogEntry(
            now,
            kind,
            LogEventCatalog.Severity(kind),
            LogEventCatalog.Module(kind),
            message));
    }

    public void Dispose()
    {
        _configGate.Dispose();
        _apiGate.Dispose();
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
            _pendingDeviceRediscover = false;
            var session = await DiscoverSingleAsync(ct).ConfigureAwait(false);
            if (session is null)
            {
                if (!_waitingForDeviceLogged)
                {
                    _logger.Info(FormattableString.Invariant(
                        $"No supported UPS found; retrying every {CurrentConfig.Device.DiscoveryIntervalSeconds} s."));
                    _waitingForDeviceLogged = true;
                }

                await DelayAsync(TimeSpan.FromSeconds(CurrentConfig.Device.DiscoveryIntervalSeconds), ct)
                    .ConfigureAwait(false);
                continue;
            }

            _waitingForDeviceLogged = false;
            _pendingDeviceRediscover = false;
            lock (_runtimeGate)
            {
                _activeSession = session;
                _samplerState = new SamplerState(null, false, null);
            }

            try
            {
                await MonitorSessionAsync(session, ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_runtimeGate)
                {
                    if (ReferenceEquals(_activeSession, session))
                    {
                        _activeSession = null;
                        _samplerState = new SamplerState(null, false, null);
                    }
                }

                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<DeviceSession?> DiscoverSingleAsync(CancellationToken ct)
    {
        var deviceConfig = CurrentConfig.Device;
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
        var initialConfig = CurrentConfig;
        var sampler = new UpsSampler(
            session.Driver,
            TimeSpan.FromSeconds(initialConfig.Device.SampleIntervalSeconds),
            _timeProvider);
        var policy = new ShutdownPolicy(
            initialConfig.Shutdown,
            session.Driver.Capabilities.OutputOffDelays,
            _timeProvider);
        UpdatePolicyStatus(policy);

        _logger.Info(FormattableString.Invariant(
            $"Monitoring UPS {session.Device.Path} with driver '{session.Factory.DriverId}' (sample every {initialConfig.Device.SampleIntervalSeconds} s)."));

        DateTimeOffset? shutdownCommitAt = null;
        var stalePolls = 0;

        while (!ct.IsCancellationRequested)
        {
            var deviceChanged = await ReloadConfigIfNeededAsync().ConfigureAwait(false);
            if (deviceChanged || _pendingDeviceRediscover)
            {
                _pendingDeviceRediscover = false;
                _logger.Info("Device configuration changed; rediscovering UPS.");
                return;
            }

            var config = CurrentConfig;
            if (policy.State == PolicyState.OnMains && policy.Options != config.Shutdown)
            {
                policy = new ShutdownPolicy(
                    config.Shutdown,
                    session.Driver.Capabilities.OutputOffDelays,
                    _timeProvider);
                shutdownCommitAt = null;
                UpdatePolicyStatus(policy);
                _logger.Info("Shutdown policy configuration applied.");
            }

            var state = await sampler.PollOnceAsync(ct).ConfigureAwait(false);
            lock (_runtimeGate)
            {
                _samplerState = state;
            }

            var now = _timeProvider.GetUtcNow();
            if (!state.IsStale && state.Latest is { } latest)
            {
                EnqueueSample(latest);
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
            UpdatePolicyStatus(policy);
            await ProcessPolicyUpdateAsync(update, session, state.Latest, ct).ConfigureAwait(false);

            if (policy.State == PolicyState.ShuttingDown && !policy.ShutdownCommitted)
            {
                if (shutdownCommitAt is null)
                {
                    shutdownCommitAt = now + TimeSpan.FromSeconds(CurrentConfig.Device.SampleIntervalSeconds);
                    _logger.Warning("Shutdown is scheduled; waiting for the next sample before issuing it.");
                }
                else if (now >= shutdownCommitAt)
                {
                    var commit = policy.CommitShutdown();
                    UpdatePolicyStatus(policy);
                    await ProcessPolicyUpdateAsync(commit, session, state.Latest, ct).ConfigureAwait(false);
                    shutdownCommitAt = null;
                }
            }
            else if (policy.State != PolicyState.ShuttingDown)
            {
                shutdownCommitAt = null;
            }

            if (policy.State == PolicyState.OnMains &&
                stalePolls >= Math.Max(3, CurrentConfig.Device.DiscoveryIntervalSeconds))
            {
                _logger.Warning("UPS is no longer responding; rediscovering.");
                return;
            }

            await DelayAsync(TimeSpan.FromSeconds(CurrentConfig.Device.SampleIntervalSeconds), ct)
                .ConfigureAwait(false);
        }
    }

    private async Task ProcessPolicyUpdateAsync(
        PolicyUpdate update,
        DeviceSession session,
        UpsSnapshot? snapshot,
        CancellationToken ct)
    {
        for (var i = 0; i < update.Events.Count; i++)
        {
            RecordPolicyEvent(update.Events[i], snapshot);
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

    private void RecordPolicyEvent(PolicyEvent policyEvent, UpsSnapshot? snapshot = null)
    {
        var detail = FormatEventDetail(policyEvent);
        LogPolicyEvent(policyEvent, detail);
        var kind = policyEvent.Kind.WireName();
        EnqueueEvent(kind, detail, policyEvent.Timestamp);
        _eventHub.Publish(ApiMapping.ToEvent(policyEvent));
        _notifications?.Enqueue(policyEvent, snapshot);
        var label = LogEventCatalog.Label(kind);
        var message = string.IsNullOrWhiteSpace(detail) ? label : FormattableString.Invariant($"{label}: {detail}");
        _logForwarding?.Enqueue(new LogEntry(
            policyEvent.Timestamp,
            kind,
            LogEventCatalog.Severity(kind),
            LogEventCatalog.Module(kind),
            message));
    }

    private async Task<ApiCommandResponse> ExecuteManualShutdownAsync(
        DeviceSession session,
        CancellationToken ct)
    {
        var config = CurrentConfig;
        var now = _timeProvider.GetUtcNow();
        var snapshot = GetLatestSnapshot();
        if (config.Shutdown.DryRun)
        {
            RecordPolicyEvent(new PolicyEvent(PolicyEventKind.ShutdownStarted, now, "manual; dry-run"), snapshot);
            _logger.Warning("Manual shutdown requested; dry-run mode: no UPS or OS action taken.");
            return new ApiCommandResponse("shutdown_os_and_ups", "ok", "dry-run");
        }

        if (config.Shutdown.UpsOutput == UpsOutputMode.StayOff)
        {
            var delay = FindOutputDelay(
                session.Driver.Capabilities.OutputOffDelays,
                config.Shutdown.UpsOutputDelayMinutes);
            if (delay is null)
            {
                var missing = FormattableString.Invariant(
                    $"No output-off delay option matches {config.Shutdown.UpsOutputDelayMinutes} minute(s).");
                _logger.Error(FormattableString.Invariant($"Manual shutdown failed: {missing}"));
                return new ApiCommandResponse("shutdown_os_and_ups", "failed", missing);
            }

            _logger.Warning(FormattableString.Invariant(
                $"sending UPS output-off command (delay {delay.Id}) for manual shutdown."));
            var result = await ExecuteDriverCommandAsync(
                session.Driver,
                UpsCommand.OutputOffAfter(delay),
                ct).ConfigureAwait(false);
            if (result.Status != CommandResultStatus.Ok)
            {
                var response = ToApiCommandResponse("shutdown_os_and_ups", result);
                _logger.Error(FormattableString.Invariant(
                    $"Manual shutdown UPS command failed: {response.Status}: {response.Reason}"));
                return response;
            }

            _logger.Info("UPS output-off command accepted.");
        }

        RecordPolicyEvent(new PolicyEvent(PolicyEventKind.ShutdownStarted, now, "manual"), snapshot);
        _logger.Warning("issuing OS shutdown (manual command).");
        var requested = await _systemPower.RequestShutdownAsync(ct).ConfigureAwait(false);
        if (!requested)
        {
            _logger.Error("OS shutdown request failed.");
            return new ApiCommandResponse("shutdown_os_and_ups", "failed", "OS shutdown request failed.");
        }

        _logger.Info("OS shutdown requested.");
        return new ApiCommandResponse("shutdown_os_and_ups", "ok", null);
    }

    private static async Task<CommandResult> ExecuteDriverCommandAsync(
        IUpsDriver driver,
        UpsCommand command,
        CancellationToken ct)
    {
        try
        {
            return await driver.ExecuteAsync(command, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is UpsTransportException or
            UpsProtocolException or
            NotSupportedException or
            IOException or
            InvalidOperationException or
            ObjectDisposedException)
        {
            return CommandResult.Failed(ex.Message);
        }
    }

    private static ApiCommandResponse ToApiCommandResponse(string id, CommandResult result)
    {
        var status = result.Status switch
        {
            CommandResultStatus.Ok => "ok",
            CommandResultStatus.NotSupported => "notSupported",
            CommandResultStatus.Failed => "failed",
            _ => "failed",
        };

        var reason = string.IsNullOrWhiteSpace(result.Reason) ? null : result.Reason;
        return new ApiCommandResponse(id, status, reason);
    }

    private static DelayOption? FindOutputDelay(IReadOnlyList<DelayOption> delays, int minutes)
    {
        var wanted = TimeSpan.FromMinutes(minutes);
        for (var i = 0; i < delays.Count; i++)
        {
            var delay = delays[i];
            if (delay is not null && delay.Delay == wanted)
            {
                return delay;
            }
        }

        return null;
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
        var result = await ExecuteDriverCommandAsync(session.Driver, command, ct).ConfigureAwait(false);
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
        await _configGate.WaitAsync().ConfigureAwait(false);
        try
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

            var previous = CurrentConfig;
            Volatile.Write(ref _config, next);
            await ApplyConfigChangeAsync(previous, next).ConfigureAwait(false);
            RecordAuditEvent("config_changed", "configuration reloaded from file");
            return DeviceChanged(previous, next);
        }
        finally
        {
            _configGate.Release();
        }
    }

    private async Task ApplyConfigChangeAsync(MecmonConfig previous, MecmonConfig next)
    {
        _logger.MinimumLevel = next.Log.Level;
        _logger.Info("Configuration reloaded.");

        if ((previous.History != next.History ||
             previous.Device.SampleIntervalSeconds != next.Device.SampleIntervalSeconds) &&
            _writer is not null)
        {
            await ReplaceWriterAsync().ConfigureAwait(false);
        }

        if (DeviceChanged(previous, next))
        {
            _pendingDeviceRediscover = true;
        }

        _notifications?.Configure(next.Notify);
        _logForwarding?.Configure(next.Log);

        if (previous.Api != next.Api)
        {
            ScheduleApiRestart();
        }
    }

    private UpsSnapshot? GetLatestSnapshot()
    {
        lock (_runtimeGate)
        {
            return _samplerState.Latest;
        }
    }

    private static bool DeviceChanged(MecmonConfig previous, MecmonConfig next)
    {
        return previous.Device.Transport != next.Device.Transport ||
            !string.Equals(previous.Device.VendorId, next.Device.VendorId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.Device.ProductId, next.Device.ProductId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.Device.SerialPort, next.Device.SerialPort, StringComparison.Ordinal);
    }

    private ApiServerOptions? BuildApiServerOptions(MecmonConfig config)
    {
        string? unixSocket = null;
        if (OperatingSystem.IsLinux() && _paths.ApiSocketPath is not null)
        {
            unixSocket = string.IsNullOrWhiteSpace(config.Api.UnixSocket)
                ? _paths.ApiSocketPath
                : config.Api.UnixSocket;
        }

        IPEndPoint? httpEndpoint = null;
        if (config.Api.Http.Enabled)
        {
            if (!IPEndPoint.TryParse(config.Api.Http.Listen, out var endpoint) || endpoint.Port <= 0)
            {
                throw new ConfigValidationException(["api.http.listen must be an IP address and port."]);
            }

            httpEndpoint = endpoint;
        }

        if (unixSocket is null && httpEndpoint is null)
        {
            return null;
        }

        var token = string.IsNullOrWhiteSpace(config.Api.Token) ? null : config.Api.Token;
        return new ApiServerOptions(httpEndpoint, unixSocket, token, ResolveStaticWebRoot());
    }

    private string? ResolveStaticWebRoot()
    {
        if (!string.IsNullOrWhiteSpace(_webRoot))
        {
            return _webRoot;
        }

        var configured = Environment.GetEnvironmentVariable("MECMON_WWWROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var beside = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(beside))
        {
            return beside;
        }

        if (OperatingSystem.IsLinux())
        {
            const string distroPath = "/usr/share/mecmon/wwwroot";
            if (Directory.Exists(distroPath))
            {
                return distroPath;
            }
        }

        return null;
    }

    private async Task StartApiAsync(MecmonConfig config, CancellationToken ct)
    {
        var options = BuildApiServerOptions(config);
        if (options is null)
        {
            return;
        }

        await _apiGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StartApiHostLockedAsync(options, ct).ConfigureAwait(false);
        }
        finally
        {
            _apiGate.Release();
        }
    }

    private async Task StartApiHostLockedAsync(ApiServerOptions options, CancellationToken ct)
    {
        var host = new ApiHost(options, this);
        try
        {
            await host.StartAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _apiHost = host;
        if (options.UnixSocketPath is not null)
        {
            _logger.Info(FormattableString.Invariant($"API listening on unix:{options.UnixSocketPath}"));
        }

        if (options.HttpEndpoint is { } endpoint)
        {
            _logger.Info(FormattableString.Invariant($"API listening on http://{endpoint.Address}:{endpoint.Port}"));
        }
    }

    private async Task StopApiAsync(CancellationToken ct)
    {
        await _apiGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopApiHostLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _apiGate.Release();
        }
    }

    private async Task StopApiHostLockedAsync(CancellationToken ct)
    {
        var host = _apiHost;
        _apiHost = null;
        if (host is null)
        {
            return;
        }

        await host.StopAsync(ct).ConfigureAwait(false);
        await host.DisposeAsync().ConfigureAwait(false);
    }

    private void ScheduleApiRestart()
    {
        _ = RestartApiSafelyAsync();
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A runtime API listener change failure is logged and the daemon keeps monitoring.")]
    private async Task RestartApiSafelyAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            if (_stopping)
            {
                return;
            }

            await _apiGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_stopping)
                {
                    return;
                }

                await StopApiHostLockedAsync(CancellationToken.None).ConfigureAwait(false);
                var options = BuildApiServerOptions(CurrentConfig);
                if (options is null)
                {
                    _logger.Info("API listeners disabled by configuration.");
                }
                else
                {
                    await StartApiHostLockedAsync(options, CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                _apiGate.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(FormattableString.Invariant($"API listener update failed: {ex.Message}"));
        }
    }

    private void UpdatePolicyStatus(ShutdownPolicy policy)
    {
        var snapshot = new PolicyStatusSnapshot(
            policy.State,
            policy.StateSince,
            policy.OutageStartedAt,
            policy.ShutdownDeadline,
            policy.ShutdownScheduledAt,
            policy.ShutdownCommitted);
        lock (_runtimeGate)
        {
            _policyStatus = snapshot;
        }
    }

    private HistoryWriter CreateWriter()
    {
        var store = _store ?? throw new InvalidOperationException("The history store is not open.");
        var config = CurrentConfig;
        return new HistoryWriter(
            store,
            config.History,
            TimeSpan.FromSeconds(config.Device.SampleIntervalSeconds),
            _timeProvider,
            message => _logger.Warning(message));
    }

    private void StartWriter()
    {
        var writer = CreateWriter();
        var cts = new CancellationTokenSource();
        var task = writer.RunAsync(cts.Token);
        lock (_writerGate)
        {
            _writer = writer;
            _writerCts = cts;
            _writerTask = task;
        }
    }

    private void StartNotifications()
    {
        var userNotifier = _userNotifier ?? throw new InvalidOperationException("User notifier is not initialized.");
        var service = new NotificationService(
            CurrentConfig.Notify,
            userNotifier,
            message => _logger.Info(message),
            message => _logger.Warning(message),
            _timeProvider);
        var cts = new CancellationTokenSource();
        _notifications = service;
        _notificationCts = cts;
        _notificationTask = service.RunAsync(cts.Token);
    }

    private async Task StopNotificationsAsync()
    {
        var cts = _notificationCts;
        var task = _notificationTask;
        var service = _notifications;
        _notificationCts = null;
        _notificationTask = null;
        _notifications = null;
        if (cts is null && service is null)
        {
            return;
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cts?.Dispose();
    }

    private void StartLogForwarding()
    {
        var service = new LogForwardingService(
            CurrentConfig.Log,
            message => _logger.Info(message),
            message => _logger.Warning(message));
        var cts = new CancellationTokenSource();
        _logForwarding = service;
        _logForwardingCts = cts;
        _logForwardingTask = service.RunAsync(cts.Token);
    }

    private async Task StopLogForwardingAsync()
    {
        var cts = _logForwardingCts;
        var task = _logForwardingTask;
        _logForwardingCts = null;
        _logForwardingTask = null;
        _logForwarding = null;
        if (cts is null)
        {
            return;
        }

        await cts.CancelAsync().ConfigureAwait(false);
        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cts.Dispose();
    }

    private async Task ReplaceWriterAsync()
    {
        HistoryWriter? oldWriter;
        CancellationTokenSource? oldCts;
        Task? oldTask;
        var writer = CreateWriter();
        var cts = new CancellationTokenSource();
        var task = writer.RunAsync(cts.Token);
        lock (_writerGate)
        {
            oldWriter = _writer;
            oldCts = _writerCts;
            oldTask = _writerTask;
            _writer = writer;
            _writerCts = cts;
            _writerTask = task;
        }

        if (oldWriter is null)
        {
            return;
        }

        if (oldCts is not null)
        {
            await oldCts.CancelAsync().ConfigureAwait(false);
        }

        if (oldTask is not null)
        {
            await oldTask.ConfigureAwait(false);
        }

        await oldWriter.DisposeAsync().ConfigureAwait(false);
        oldCts?.Dispose();
    }

    private async Task StopWriterAsync()
    {
        HistoryWriter? writer;
        CancellationTokenSource? cts;
        Task? task;
        lock (_writerGate)
        {
            writer = _writer;
            cts = _writerCts;
            task = _writerTask;
            _writer = null;
            _writerCts = null;
            _writerTask = null;
        }

        if (writer is null)
        {
            return;
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        if (task is not null)
        {
            await task.ConfigureAwait(false);
        }

        await writer.DisposeAsync().ConfigureAwait(false);
        cts?.Dispose();
    }

    private void EnqueueSample(UpsSnapshot snapshot)
    {
        lock (_writerGate)
        {
            _writer?.Enqueue(snapshot);
        }
    }

    private void EnqueueEvent(string kind, string? detail, DateTimeOffset timestamp)
    {
        lock (_writerGate)
        {
            _writer?.EnqueueEvent(kind, detail, timestamp);
        }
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

    private sealed record PolicyStatusSnapshot(
        PolicyState State,
        DateTimeOffset StateSince,
        DateTimeOffset? OutageStartedAt,
        DateTimeOffset? ShutdownDeadline,
        DateTimeOffset? ShutdownScheduledAt,
        bool ShutdownCommitted);
}
