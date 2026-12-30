using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows.Input;
using Mecmon.Core;

namespace Mecmon.Ui;

public sealed record NavItem(string Key, string Label, string Icon);

public sealed class UiEventItem
{
    public UiEventItem(UiEvent apiEvent, bool useUtc = false)
    {
        ArgumentNullException.ThrowIfNull(apiEvent);
        Timestamp = apiEvent.Timestamp;
        Kind = apiEvent.Kind;
        Detail = apiEvent.Detail;
        DurationSeconds = apiEvent.DurationSeconds;
        TimeText = useUtc
            ? apiEvent.Timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : apiEvent.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Severity = UiText.EventSeverity(apiEvent.Kind);
        SeverityIcon = Severity switch
        {
            "Critical" => "✖",
            "Warning" => "▲",
            _ => "●",
        };
        IsCritical = Severity == "Critical";
        IsWarning = Severity == "Warning";
        IsInfo = Severity == "Info";
        Module = UiText.EventModule(apiEvent.Kind);
        Description = UiText.EventDescription(apiEvent);
        Key = FormattableString.Invariant(
            $"{Timestamp.ToUnixTimeSeconds()}|{Kind}|{Detail ?? string.Empty}|{DurationSeconds ?? double.NaN}");
        var local = apiEvent.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Summary = FormattableString.Invariant($"{local} · {Description}");
    }

    public DateTimeOffset Timestamp { get; }

    public string Kind { get; }

    public string? Detail { get; }

    public double? DurationSeconds { get; }

    public string TimeText { get; }

    public string Severity { get; }

    public string SeverityIcon { get; }

    public bool IsCritical { get; }

    public bool IsWarning { get; }

    public bool IsInfo { get; }

    public string Module { get; }

    public string Description { get; }

    public string Key { get; }

    public string Summary { get; }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const string EmptyValue = "—";

    private readonly IUpsClient _client;
    private readonly Action<Action> _dispatch;
    private readonly Action<UiThemePreference>? _themeChanged;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, LogPreset> _logPresets = new(StringComparer.Ordinal);
    private CancellationTokenSource? _runCts;
    private NavItem _selectedNavItem;
    private bool _sidebarVisible = true;
    private bool _autoSidebarWide = true;
    private string _sidebarStatusText = "Connecting…";
    private string _sidebarDeviceText = "No UPS device";
    private string _logSearchText = string.Empty;
    private string _selectedLogSeverity = "All severities";
    private string _selectedLogModule = "All modules";
    private string _selectedLogRange = "Last 7 days";
    private string _selectedLogTimeFormat = "Local time";
    private string _selectedLogExportFormat = "CSV";
    private int _selectedLogPageSize = 50;
    private string _logSortColumn = "Time";
    private bool _logSortDescending = true;
    private int _logOffset;
    private long _logTotal;
    private bool _logHasNext;
    private bool _logHasPrevious;
    private string _logCountText = "0 events";
    private string _logPageText = "Page 1 of 1";
    private string _logMessage = string.Empty;
    private string _logPresetName = string.Empty;
    private string _selectedLogPreset = string.Empty;
    private string _logSelectedDetail = string.Empty;
    private bool _logSelectedDetailVisible;
    private int _logQueryVersion;
    private UiThemePreference _themePreference = UiThemePreference.Auto;
    private bool _smtpEditorVisible;
    private bool _communicationOk;
    private bool _upsNormal;
    private bool _utilityNormal;
    private bool _acFlowActive;
    private bool _batteryFlowActive;
    private string _flowModeTitle = "Waiting for UPS data";
    private string _acPathLabel = "AC bypass";
    private string _inverterStatusText = "Standby";
    private bool _logEmpty = true;
    private MecmonConfig? _config;
    private UiPolicyStatus? _policy;

    private string _connectionText = "Connecting…";
    private bool _connected;
    private string _deviceText = "No UPS device";
    private string _statusError = string.Empty;
    private bool _hasStatusError;
    private string _inputVoltageText = EmptyValue;
    private string _inputFaultVoltageText = EmptyValue;
    private string _outputVoltageText = EmptyValue;
    private string _loadPercentText = EmptyValue;
    private string _frequencyText = EmptyValue;
    private string _batteryVoltageText = EmptyValue;
    private string _temperatureText = EmptyValue;
    private string _statusTokensText = EmptyValue;
    private bool _onBattery;
    private bool _batteryLow;
    private bool _avrActive;
    private bool _fault;
    private bool _lineInteractive;
    private bool _selfTest;
    private bool _shutdownActive;
    private bool _beeperEnabled;
    private string _policyStateText = "On mains";
    private bool _outageBannerVisible;
    private string _outageBannerText = string.Empty;
    private IReadOnlyList<UiHistorySample> _historySamples = [];
    private string _historyStatsText = string.Empty;
    private string _historyError = string.Empty;
    private string _commandMessage = string.Empty;
    private string _minutesText = "5";
    private bool _longTestWarningVisible;
    private bool _confirmationVisible;
    private string _confirmationText = string.Empty;
    private string? _pendingConfirmation;
    private string _settingsMessage = string.Empty;
    private string _testNotificationMessage = string.Empty;
    private string _trayState = "disconnected";

    private string _graceSecondsText = "120";
    private string _lowSecondsText = "0";
    private bool _stayOffOutput = true;
    private string _upsDelayMinutesText = "3";
    private string _sampleIntervalText = "2";
    private bool _httpEnabled;
    private string _httpListen = "127.0.0.1:8080";
    private string _apiToken = string.Empty;
    private bool _desktopNotifications = true;
    private bool _smtpEnabled;
    private string _smtpHost = string.Empty;
    private string _smtpPortText = "587";
    private bool _smtpUseTls = true;
    private string _smtpUsername = string.Empty;
    private string _smtpPassword = string.Empty;
    private string _smtpFrom = string.Empty;
    private string _smtpToText = string.Empty;
    private string _webhook = string.Empty;
    private string _notifyEventsText = string.Empty;
    private bool _syslogEnabled;
    private string _syslogHost = "127.0.0.1";
    private string _syslogPortText = "514";
    private string _syslogProtocol = "UDP";
    private bool _windowsEventLogEnabled;
    private string _windowsEventLogSource = "mecmon";
    private bool _openTelemetryEnabled;
    private string _openTelemetryEndpoint = "http://127.0.0.1:4318/v1/logs";

    public MainViewModel(
        IUpsClient client,
        Action<Action>? dispatch = null,
        TimeProvider? timeProvider = null,
        Action<UiThemePreference>? themeChanged = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _dispatch = dispatch ?? (static action => action());
        _themeChanged = themeChanged;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _selectedNavItem = NavItems[0];

        RefreshCommand = new AsyncCommand(RefreshAsync);
        ToggleSidebarCommand = new RelayCommand(ToggleSidebar);
        SelectAboutCommand = new RelayCommand(_ => SelectedNavItem = AboutNavItem);
        CycleThemeCommand = new AsyncCommand(CycleThemeAsync);
        SaveSettingsCommand = new AsyncCommand(async () => { _ = await SaveSettingsAsync(); });
        ReloadSettingsCommand = new AsyncCommand(() => LoadSettingsAsync());
        OpenSmtpEditorCommand = new AsyncCommand(OpenSmtpEditorAsync);
        CloseSmtpEditorCommand = new AsyncCommand(CloseSmtpEditorAsync);
        SaveSmtpEditorCommand = new AsyncCommand(SaveSmtpEditorAsync);
        SortLogsCommand = new RelayCommand(SortLogs);
        ClearLogFiltersCommand = new RelayCommand(ClearLogFilters);
        RefreshLogsCommand = new AsyncCommand(() => LoadEventsAsync());
        NextLogPageCommand = new AsyncCommand(NextLogPageAsync);
        PreviousLogPageCommand = new AsyncCommand(PreviousLogPageAsync);
        SaveLogPresetCommand = new RelayCommand(SaveLogPreset);
        ApplyLogPresetCommand = new RelayCommand(ApplyLogPreset);
        BatteryTest10sCommand = new AsyncCommand(() => SendCommandAsync("battery_test_10s", null));
        BatteryLowVoltageTestCommand = new AsyncCommand(() => SendCommandAsync("battery_low_voltage_test", null));
        SwitchBuzzerCommand = new AsyncCommand(() => SendCommandAsync("switch_buzzer", null));
        CancelTestCommand = new AsyncCommand(() => SendCommandAsync("cancel_test", null));
        CancelShutdownCommand = new AsyncCommand(() => SendCommandAsync("cancel_shutdown", null));
        BatteryTestMinutesCommand = new AsyncCommand(RunTimedBatteryTestAsync);
        ShutdownRequestCommand = new AsyncCommand(RequestShutdownAsync);
        ConfirmCommand = new AsyncCommand(ConfirmAsync);
        CancelConfirmationCommand = new AsyncCommand(CancelConfirmationAsync);
        TestSmtpCommand = new AsyncCommand(() => SaveAndSendTestNotificationAsync("smtp"));
        TestDesktopCommand = new AsyncCommand(() => SendTestNotificationAsync("desktop"));
    }

    public event Action<UiEvent>? EventReceived;

    public ObservableCollection<UiEventItem> Events { get; } = [];

    public IReadOnlyList<NavItem> NavItems { get; } =
    [
        new("overview", "Overview", "M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z"),
        new("history", "History", "M12 2 L20 4 L22 12 L20 20 L12 22 L4 20 L2 12 L4 4 Z M11 7 H13 V12 H11 Z M12 12 L16 15 L15 16.5 L11 14 Z"),
        new("control", "UPS Control", "M13 2 L4 14 H11 L10 22 L20 10 H13 Z"),
        new("settings", "Settings", "M5 4 H9 V20 H5 Z M10 9 H14 V20 H10 Z M15 2 H19 V20 H15 Z"),
        new("log", "Log", "M4 6 H20 V8 H4 Z M4 11 H20 V13 H4 Z M4 16 H20 V18 H4 Z"),
    ];

    public NavItem AboutNavItem { get; } = new(
        "about",
        "About",
        "M11 6 H13 V8 H11 Z M11 10 H13 V18 H11 Z M12 2 C6.48 2 2 6.48 2 12 S6.48 22 12 22 S22 17.52 22 12 S17.52 2 12 2 Z");

    public string SidebarStatusText
    {
        get => _sidebarStatusText;
        private set => SetProperty(ref _sidebarStatusText, value);
    }

    public string SidebarDeviceText
    {
        get => _sidebarDeviceText;
        private set => SetProperty(ref _sidebarDeviceText, value);
    }

    public ICommand SelectAboutCommand { get; }

    public NavItem SelectedNavItem
    {
        get => _selectedNavItem;
        set
        {
            if (value is not null && SetProperty(ref _selectedNavItem, value))
            {
                OnPropertyChanged(nameof(IsOverviewPage));
                OnPropertyChanged(nameof(IsHistoryPage));
                OnPropertyChanged(nameof(IsControlPage));
                OnPropertyChanged(nameof(IsSettingsPage));
                OnPropertyChanged(nameof(IsLogPage));
                OnPropertyChanged(nameof(IsAboutPage));
            }
        }
    }

    public bool IsOverviewPage => _selectedNavItem.Key == "overview";

    public bool IsHistoryPage => _selectedNavItem.Key == "history";

    public bool IsControlPage => _selectedNavItem.Key == "control";

    public bool IsSettingsPage => _selectedNavItem.Key == "settings";

    public bool IsLogPage => _selectedNavItem.Key == "log";

    public bool IsAboutPage => _selectedNavItem.Key == "about";

    public bool SidebarVisible
    {
        get => _sidebarVisible;
        private set
        {
            if (SetProperty(ref _sidebarVisible, value))
            {
                OnPropertyChanged(nameof(SidebarCollapsed));
                OnPropertyChanged(nameof(SidebarWidth));
                OnPropertyChanged(nameof(SidebarButtonTooltip));
            }
        }
    }

    public bool SidebarCollapsed => !SidebarVisible;

    public double SidebarWidth => SidebarVisible ? 210 : 56;

    public string SidebarButtonTooltip => SidebarVisible ? "Collapse sidebar" : "Expand sidebar";

    public ICommand ToggleSidebarCommand { get; }

    public UiCopy Copy { get; } = new();

    public UiThemePreference ThemePreference => _themePreference;

    public string ThemeIconText => _themePreference switch
    {
        UiThemePreference.Light => "☀",
        UiThemePreference.Dark => "☾",
        _ => "◐",
    };

    public string ThemeIconData => _themePreference switch
    {
        UiThemePreference.Light =>
            "M11 1 H13 V4 H11 Z M11 20 H13 V23 H11 Z M1 11 H4 V13 H1 Z M20 11 H23 V13 H20 Z M4.2 5.6 L5.6 4.2 L7.8 6.4 L6.4 7.8 Z M16.2 17.6 L17.6 16.2 L19.8 18.4 L18.4 19.8 Z M4.2 18.4 L6.4 16.2 L7.8 17.6 L5.6 19.8 Z M16.2 6.4 L18.4 4.2 L19.8 5.6 L17.6 7.8 Z M12 7 C9.24 7 7 9.24 7 12 S9.24 17 12 17 S17 14.76 17 12 S14.76 7 12 7 Z",
        UiThemePreference.Dark =>
            "M12 3 C7.03 3 3 7.03 3 12 S7.03 21 12 21 C14.09 21 16.01 20.29 17.5 19.1 C13.9 18.6 11.1 15.5 11.1 11.7 C11.1 8.4 13.2 5.6 16.2 4.5 C14.9 3.5 13.5 3 12 3 Z",
        _ => "M12 2 C6.48 2 2 6.48 2 12 S6.48 22 12 22 Z",
    };

    public string ThemeTooltip => FormattableString.Invariant(
        $"Theme: {ThemeLabel(_themePreference)} (click to change)");

    public ICommand RefreshCommand { get; }

    public ICommand CycleThemeCommand { get; }

    public bool CommunicationOk
    {
        get => _communicationOk;
        private set => SetProperty(ref _communicationOk, value);
    }

    public bool UpsNormal
    {
        get => _upsNormal;
        private set => SetProperty(ref _upsNormal, value);
    }

    public bool UtilityNormal
    {
        get => _utilityNormal;
        private set => SetProperty(ref _utilityNormal, value);
    }

    public bool AcFlowActive
    {
        get => _acFlowActive;
        private set => SetProperty(ref _acFlowActive, value);
    }

    public bool BatteryFlowActive
    {
        get => _batteryFlowActive;
        private set => SetProperty(ref _batteryFlowActive, value);
    }

    public string FlowModeTitle
    {
        get => _flowModeTitle;
        private set => SetProperty(ref _flowModeTitle, value);
    }

    public string AcPathLabel
    {
        get => _acPathLabel;
        private set => SetProperty(ref _acPathLabel, value);
    }

    public string InverterStatusText
    {
        get => _inverterStatusText;
        private set => SetProperty(ref _inverterStatusText, value);
    }

    public bool SmtpEditorVisible
    {
        get => _smtpEditorVisible;
        private set => SetProperty(ref _smtpEditorVisible, value);
    }

    public ICommand SaveSettingsCommand { get; }

    public ICommand ReloadSettingsCommand { get; }

    public ICommand OpenSmtpEditorCommand { get; }

    public ICommand CloseSmtpEditorCommand { get; }

    public ICommand SaveSmtpEditorCommand { get; }

    public ICommand BatteryTest10sCommand { get; }

    public ICommand BatteryLowVoltageTestCommand { get; }

    public ICommand SwitchBuzzerCommand { get; }

    public ICommand CancelTestCommand { get; }

    public ICommand CancelShutdownCommand { get; }

    public ICommand BatteryTestMinutesCommand { get; }

    public ICommand ShutdownRequestCommand { get; }

    public ICommand ConfirmCommand { get; }

    public ICommand CancelConfirmationCommand { get; }

    public ICommand TestSmtpCommand { get; }

    public ICommand TestDesktopCommand { get; }

    public string ConnectionText
    {
        get => _connectionText;
        private set => SetProperty(ref _connectionText, value);
    }

    public bool Connected
    {
        get => _connected;
        private set => SetProperty(ref _connected, value);
    }

    public string DeviceText
    {
        get => _deviceText;
        private set => SetProperty(ref _deviceText, value);
    }

    public string StatusError
    {
        get => _statusError;
        private set
        {
            if (SetProperty(ref _statusError, value))
            {
                HasStatusError = value.Length > 0;
            }
        }
    }

    public bool HasStatusError
    {
        get => _hasStatusError;
        private set => SetProperty(ref _hasStatusError, value);
    }

    public bool LogEmpty
    {
        get => _logEmpty;
        private set => SetProperty(ref _logEmpty, value);
    }

    public IReadOnlyList<string> LogSeverityOptions { get; } =
        ["All severities", .. LogEventCatalog.Severities];

    public IReadOnlyList<string> LogModuleOptions { get; } =
        ["All modules", .. LogEventCatalog.Modules];

    public IReadOnlyList<string> LogRangeOptions { get; } =
        ["Last 24 hours", "Last 7 days", "Last 30 days"];

    public IReadOnlyList<string> LogTimeFormatOptions { get; } =
        ["Local time", "UTC (ISO 8601)"];

    public IReadOnlyList<string> LogExportFormatOptions { get; } =
        ["CSV", "JSON", "Excel (.xlsx)"];

    public IReadOnlyList<int> LogPageSizeOptions { get; } = [25, 50, 100];

    public IReadOnlyList<string> SyslogProtocolOptions { get; } = ["UDP", "TCP"];

    public ObservableCollection<string> LogPresetOptions { get; } = [];

    public string LogSearchText
    {
        get => _logSearchText;
        set
        {
            if (SetProperty(ref _logSearchText, value ?? string.Empty))
            {
                ReloadLogPageFromFilters();
            }
        }
    }

    public string SelectedLogSeverity
    {
        get => _selectedLogSeverity;
        set
        {
            if (SetProperty(ref _selectedLogSeverity, value ?? "All severities"))
            {
                ReloadLogPageFromFilters();
            }
        }
    }

    public string SelectedLogModule
    {
        get => _selectedLogModule;
        set
        {
            if (SetProperty(ref _selectedLogModule, value ?? "All modules"))
            {
                ReloadLogPageFromFilters();
            }
        }
    }

    public string SelectedLogRange
    {
        get => _selectedLogRange;
        set
        {
            if (SetProperty(ref _selectedLogRange, value ?? "Last 7 days"))
            {
                ReloadLogPageFromFilters();
            }
        }
    }

    public string SelectedLogTimeFormat
    {
        get => _selectedLogTimeFormat;
        set
        {
            if (SetProperty(ref _selectedLogTimeFormat, value ?? "Local time"))
            {
                _ = LoadEventsAsync();
            }
        }
    }

    public string SelectedLogExportFormat
    {
        get => _selectedLogExportFormat;
        set => SetProperty(ref _selectedLogExportFormat, value ?? "CSV");
    }

    public int SelectedLogPageSize
    {
        get => _selectedLogPageSize;
        set
        {
            var normalized = value is 25 or 50 or 100 ? value : 50;
            if (SetProperty(ref _selectedLogPageSize, normalized))
            {
                ReloadLogPageFromFilters();
            }
        }
    }

    public string LogPresetName
    {
        get => _logPresetName;
        set => SetProperty(ref _logPresetName, value ?? string.Empty);
    }

    public string SelectedLogPreset
    {
        get => _selectedLogPreset;
        set => SetProperty(ref _selectedLogPreset, value ?? string.Empty);
    }

    public string LogTimeHeader => LogHeader("Time");

    public string LogSeverityHeader => LogHeader("Severity");

    public string LogModuleHeader => LogHeader("Module");

    public string LogDescriptionHeader => LogHeader("Description");

    public string LogCountText
    {
        get => _logCountText;
        private set => SetProperty(ref _logCountText, value);
    }

    public string LogPageText
    {
        get => _logPageText;
        private set => SetProperty(ref _logPageText, value);
    }

    public string LogMessage
    {
        get => _logMessage;
        private set => SetProperty(ref _logMessage, value);
    }

    public string LogSelectedDetail
    {
        get => _logSelectedDetail;
        private set => SetProperty(ref _logSelectedDetail, value);
    }

    public bool LogSelectedDetailVisible
    {
        get => _logSelectedDetailVisible;
        private set => SetProperty(ref _logSelectedDetailVisible, value);
    }

    public ICommand SortLogsCommand { get; }

    public ICommand ClearLogFiltersCommand { get; }

    public ICommand RefreshLogsCommand { get; }

    public ICommand NextLogPageCommand { get; }

    public ICommand PreviousLogPageCommand { get; }

    public ICommand SaveLogPresetCommand { get; }

    public ICommand ApplyLogPresetCommand { get; }

    public string InputVoltageText
    {
        get => _inputVoltageText;
        private set => SetProperty(ref _inputVoltageText, value);
    }

    public string InputFaultVoltageText
    {
        get => _inputFaultVoltageText;
        private set => SetProperty(ref _inputFaultVoltageText, value);
    }

    public string OutputVoltageText
    {
        get => _outputVoltageText;
        private set => SetProperty(ref _outputVoltageText, value);
    }

    public string LoadPercentText
    {
        get => _loadPercentText;
        private set => SetProperty(ref _loadPercentText, value);
    }

    public string FrequencyText
    {
        get => _frequencyText;
        private set => SetProperty(ref _frequencyText, value);
    }

    public string BatteryVoltageText
    {
        get => _batteryVoltageText;
        private set => SetProperty(ref _batteryVoltageText, value);
    }

    public string TemperatureText
    {
        get => _temperatureText;
        private set => SetProperty(ref _temperatureText, value);
    }

    public string StatusTokensText
    {
        get => _statusTokensText;
        private set => SetProperty(ref _statusTokensText, value);
    }

    public bool OnBattery
    {
        get => _onBattery;
        private set => SetProperty(ref _onBattery, value);
    }

    public bool BatteryLow
    {
        get => _batteryLow;
        private set => SetProperty(ref _batteryLow, value);
    }

    public bool AvrActive
    {
        get => _avrActive;
        private set => SetProperty(ref _avrActive, value);
    }

    public bool Fault
    {
        get => _fault;
        private set => SetProperty(ref _fault, value);
    }

    public bool LineInteractive
    {
        get => _lineInteractive;
        private set => SetProperty(ref _lineInteractive, value);
    }

    public bool SelfTest
    {
        get => _selfTest;
        private set => SetProperty(ref _selfTest, value);
    }

    public bool ShutdownActive
    {
        get => _shutdownActive;
        private set => SetProperty(ref _shutdownActive, value);
    }

    public bool BeeperEnabled
    {
        get => _beeperEnabled;
        private set => SetProperty(ref _beeperEnabled, value);
    }

    public string PolicyStateText
    {
        get => _policyStateText;
        private set => SetProperty(ref _policyStateText, value);
    }

    public bool OutageBannerVisible
    {
        get => _outageBannerVisible;
        private set => SetProperty(ref _outageBannerVisible, value);
    }

    public string OutageBannerText
    {
        get => _outageBannerText;
        private set => SetProperty(ref _outageBannerText, value);
    }

    public IReadOnlyList<UiHistorySample> HistorySamples
    {
        get => _historySamples;
        private set => SetProperty(ref _historySamples, value);
    }

    public string HistoryStatsText
    {
        get => _historyStatsText;
        private set => SetProperty(ref _historyStatsText, value);
    }

    public string HistoryError
    {
        get => _historyError;
        private set => SetProperty(ref _historyError, value);
    }

    public string CommandMessage
    {
        get => _commandMessage;
        private set => SetProperty(ref _commandMessage, value);
    }

    public string MinutesText
    {
        get => _minutesText;
        set
        {
            if (SetProperty(ref _minutesText, value))
            {
                LongTestWarningVisible = TryParseInt(value, out var minutes) && minutes >= 10;
            }
        }
    }

    public bool LongTestWarningVisible
    {
        get => _longTestWarningVisible;
        private set => SetProperty(ref _longTestWarningVisible, value);
    }

    public bool ConfirmationVisible
    {
        get => _confirmationVisible;
        private set => SetProperty(ref _confirmationVisible, value);
    }

    public string ConfirmationText
    {
        get => _confirmationText;
        private set => SetProperty(ref _confirmationText, value);
    }

    public string SettingsMessage
    {
        get => _settingsMessage;
        private set => SetProperty(ref _settingsMessage, value);
    }

    public string TestNotificationMessage
    {
        get => _testNotificationMessage;
        private set => SetProperty(ref _testNotificationMessage, value);
    }

    public string TrayState
    {
        get => _trayState;
        private set => SetProperty(ref _trayState, value);
    }

    public string GraceSecondsText
    {
        get => _graceSecondsText;
        set => SetProperty(ref _graceSecondsText, value);
    }

    public string LowSecondsText
    {
        get => _lowSecondsText;
        set => SetProperty(ref _lowSecondsText, value);
    }

    public bool StayOffOutput
    {
        get => _stayOffOutput;
        set => SetProperty(ref _stayOffOutput, value);
    }

    public string UpsDelayMinutesText
    {
        get => _upsDelayMinutesText;
        set => SetProperty(ref _upsDelayMinutesText, value);
    }

    public string SampleIntervalText
    {
        get => _sampleIntervalText;
        set => SetProperty(ref _sampleIntervalText, value);
    }

    public bool HttpEnabled
    {
        get => _httpEnabled;
        set => SetProperty(ref _httpEnabled, value);
    }

    public string HttpListen
    {
        get => _httpListen;
        set => SetProperty(ref _httpListen, value);
    }

    public string ApiToken
    {
        get => _apiToken;
        set => SetProperty(ref _apiToken, value);
    }

    public bool DesktopNotifications
    {
        get => _desktopNotifications;
        set => SetProperty(ref _desktopNotifications, value);
    }

    public bool SmtpEnabled
    {
        get => _smtpEnabled;
        set => SetProperty(ref _smtpEnabled, value);
    }

    public string SmtpHost
    {
        get => _smtpHost;
        set => SetProperty(ref _smtpHost, value);
    }

    public string SmtpPortText
    {
        get => _smtpPortText;
        set => SetProperty(ref _smtpPortText, value);
    }

    public bool SmtpUseTls
    {
        get => _smtpUseTls;
        set => SetProperty(ref _smtpUseTls, value);
    }

    public string SmtpUsername
    {
        get => _smtpUsername;
        set => SetProperty(ref _smtpUsername, value);
    }

    public string SmtpPassword
    {
        get => _smtpPassword;
        set => SetProperty(ref _smtpPassword, value);
    }

    public string SmtpFrom
    {
        get => _smtpFrom;
        set => SetProperty(ref _smtpFrom, value);
    }

    public string SmtpToText
    {
        get => _smtpToText;
        set => SetProperty(ref _smtpToText, value);
    }

    public string Webhook
    {
        get => _webhook;
        set => SetProperty(ref _webhook, value);
    }

    public string NotifyEventsText
    {
        get => _notifyEventsText;
        set => SetProperty(ref _notifyEventsText, value);
    }

    public bool SyslogEnabled
    {
        get => _syslogEnabled;
        set => SetProperty(ref _syslogEnabled, value);
    }

    public string SyslogHost
    {
        get => _syslogHost;
        set => SetProperty(ref _syslogHost, value);
    }

    public string SyslogPortText
    {
        get => _syslogPortText;
        set => SetProperty(ref _syslogPortText, value);
    }

    public string SelectedSyslogProtocol
    {
        get => _syslogProtocol;
        set => SetProperty(ref _syslogProtocol, value);
    }

    public bool WindowsEventLogEnabled
    {
        get => _windowsEventLogEnabled;
        set => SetProperty(ref _windowsEventLogEnabled, value);
    }

    public string WindowsEventLogSource
    {
        get => _windowsEventLogSource;
        set => SetProperty(ref _windowsEventLogSource, value);
    }

    public bool OpenTelemetryEnabled
    {
        get => _openTelemetryEnabled;
        set => SetProperty(ref _openTelemetryEnabled, value);
    }

    public string OpenTelemetryEndpoint
    {
        get => _openTelemetryEndpoint;
        set => SetProperty(ref _openTelemetryEndpoint, value);
    }

    public bool ShouldDisplayDesktopEvent(UiEvent apiEvent)
    {
        ArgumentNullException.ThrowIfNull(apiEvent);
        var notify = _config?.Notify;
        if (notify is null)
        {
            return true;
        }

        if (!notify.Desktop)
        {
            return false;
        }

        if (notify.Events.Length == 0)
        {
            return true;
        }

        for (var i = 0; i < notify.Events.Length; i++)
        {
            if (string.Equals(notify.Events[i], apiEvent.Kind, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public void Start()
    {
        if (_runCts is not null)
        {
            return;
        }

        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;
        _ = Task.Run(() => PollLoopAsync(ct), ct);
        _ = Task.Run(() => EventLoopAsync(ct), ct);
    }

    public async Task StopAsync()
    {
        var cts = _runCts;
        _runCts = null;
        if (cts is null)
        {
            return;
        }

        await cts.CancelAsync().ConfigureAwait(false);
        cts.Dispose();
    }

    public void Dispose()
    {
        var cts = _runCts;
        _runCts = null;
        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        cts.Dispose();
    }

    public async Task RefreshAsync()
    {
        await RefreshStatusAsync().ConfigureAwait(false);
        await RefreshHistoryAsync().ConfigureAwait(false);
        await LoadEventsAsync().ConfigureAwait(false);
    }

    public async Task LoadEventsAsync(CancellationToken ct = default)
    {
        var version = Interlocked.Increment(ref _logQueryVersion);
        try
        {
            var now = _timeProvider.GetUtcNow();
            var from = _selectedLogRange switch
            {
                "Last 24 hours" => now - TimeSpan.FromHours(24),
                "Last 30 days" => now - TimeSpan.FromDays(30),
                _ => now - TimeSpan.FromDays(7),
            };
            var query = new UiEventQuery(
                from,
                now,
                string.IsNullOrWhiteSpace(_logSearchText) ? null : _logSearchText.Trim(),
                string.Equals(_selectedLogSeverity, "All severities", StringComparison.Ordinal)
                    ? null
                    : _selectedLogSeverity,
                string.Equals(_selectedLogModule, "All modules", StringComparison.Ordinal)
                    ? null
                    : _selectedLogModule,
                _logSortColumn,
                _logSortDescending,
                _logOffset,
                _selectedLogPageSize);
            var page = await _client.GetEventsAsync(query, ct).ConfigureAwait(false);
            _dispatch(() =>
            {
                if (version == _logQueryVersion)
                {
                    ApplyLogPage(page);
                }
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UiApiException)
        {
        }
    }

    public async Task LoadSettingsAsync(CancellationToken ct = default)
    {
        try
        {
            var config = await _client.GetConfigAsync(ct).ConfigureAwait(false);
            _config = config;
            _dispatch(() =>
            {
                ApplyConfig(config);
                SettingsMessage = string.Empty;
            });
        }
        catch (UiApiException ex)
        {
            _dispatch(() => SettingsMessage = ex.Message);
        }
    }

    public async Task<bool> SaveSettingsAsync()
    {
        if (!TryParseInt(GraceSecondsText, out var grace) ||
            !TryParseInt(LowSecondsText, out var low) ||
            !TryParseInt(UpsDelayMinutesText, out var delayMinutes) ||
            !TryParseInt(SampleIntervalText, out var sampleInterval) ||
            !TryParseInt(SmtpPortText, out var smtpPort) ||
            !TryParseInt(SyslogPortText, out var syslogPort))
        {
            _dispatch(() => SettingsMessage = "Timers, intervals, SMTP port and syslog port must be whole numbers.");
            return false;
        }

        var baseConfig = _config ?? new MecmonConfig();
        var smtp = SmtpEnabled
            ? new SmtpConfig
            {
                Host = NullIfBlank(SmtpHost),
                Port = smtpPort,
                UseTls = SmtpUseTls,
                Username = NullIfBlank(SmtpUsername),
                Password = SmtpPassword.Length == 0 ? null : SmtpPassword,
                From = NullIfBlank(SmtpFrom),
                To = ParseList(SmtpToText),
            }
            : null;
        var notify = baseConfig.Notify with
        {
            Desktop = DesktopNotifications,
            Smtp = smtp,
            Webhook = NullIfBlank(Webhook),
            Events = ParseList(NotifyEventsText),
        };
        var api = baseConfig.Api with
        {
            Token = NullIfBlank(ApiToken),
            Http = baseConfig.Api.Http with
            {
                Enabled = HttpEnabled,
                Listen = string.IsNullOrWhiteSpace(HttpListen)
                    ? baseConfig.Api.Http.Listen
                    : HttpListen.Trim(),
            },
        };
        var shutdown = baseConfig.Shutdown with
        {
            OnBatteryGraceSeconds = grace,
            OnBatteryLowSeconds = low,
            UpsOutput = StayOffOutput ? UpsOutputMode.StayOff : UpsOutputMode.Off,
            UpsOutputDelayMinutes = delayMinutes,
        };
        var log = baseConfig.Log with
        {
            Syslog = new SyslogConfig
            {
                Enabled = SyslogEnabled,
                Host = NullIfBlank(SyslogHost) ?? string.Empty,
                Port = syslogPort,
                Protocol = string.Equals(SelectedSyslogProtocol, "TCP", StringComparison.OrdinalIgnoreCase)
                    ? SyslogProtocol.Tcp
                    : SyslogProtocol.Udp,
            },
            WindowsEventLog = new WindowsEventLogConfig
            {
                Enabled = WindowsEventLogEnabled,
                Source = NullIfBlank(WindowsEventLogSource) ?? string.Empty,
            },
            OpenTelemetry = new OpenTelemetryConfig
            {
                Enabled = OpenTelemetryEnabled,
                Endpoint = NullIfBlank(OpenTelemetryEndpoint) ?? string.Empty,
            },
        };
        var updated = baseConfig with
        {
            Device = baseConfig.Device with { SampleIntervalSeconds = sampleInterval },
            Shutdown = shutdown,
            Api = api,
            Notify = notify,
            Log = log,
        };

        try
        {
            var saved = await _client.SaveConfigAsync(updated).ConfigureAwait(false);
            _config = saved;
            _dispatch(() =>
            {
                ApplyConfig(saved);
                SettingsMessage = "Settings saved.";
            });
            return true;
        }
        catch (UiApiException ex)
        {
            _dispatch(() => SettingsMessage = ex.Message);
            return false;
        }
    }

    private Task OpenSmtpEditorAsync()
    {
        _dispatch(() => SmtpEditorVisible = true);
        return Task.CompletedTask;
    }

    private Task CloseSmtpEditorAsync()
    {
        _dispatch(() => SmtpEditorVisible = false);
        return Task.CompletedTask;
    }

    private async Task SaveSmtpEditorAsync()
    {
        if (await SaveSettingsAsync().ConfigureAwait(false))
        {
            _dispatch(() => SmtpEditorVisible = false);
        }
    }

    private void ToggleSidebar(object? parameter)
    {
        _dispatch(() => SidebarVisible = !SidebarVisible);
    }

    public void ApplyResponsiveWidth(double width)
    {
        var wide = width >= 900;
        if (wide == _autoSidebarWide)
        {
            return;
        }

        _autoSidebarWide = wide;
        _dispatch(() => SidebarVisible = wide);
    }

    private Task CycleThemeAsync()
    {
        _dispatch(() =>
        {
            _themePreference = _themePreference switch
            {
                UiThemePreference.Auto => UiThemePreference.Light,
                UiThemePreference.Light => UiThemePreference.Dark,
                _ => UiThemePreference.Auto,
            };
            OnPropertyChanged(nameof(ThemePreference));
            OnPropertyChanged(nameof(ThemeIconText));
            OnPropertyChanged(nameof(ThemeIconData));
            OnPropertyChanged(nameof(ThemeTooltip));
            _themeChanged?.Invoke(_themePreference);
        });
        return Task.CompletedTask;
    }

    private static string ThemeLabel(UiThemePreference preference) => preference switch
    {
        UiThemePreference.Light => "Light",
        UiThemePreference.Dark => "Dark",
        _ => "Auto (system)",
    };

    private async Task PollLoopAsync(CancellationToken ct)
    {
        try
        {
            await LoadSettingsAsync(ct).ConfigureAwait(false);
            await RefreshHistoryAsync(ct).ConfigureAwait(false);
            await LoadEventsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshStatusAsync(ct).ConfigureAwait(false);
                await RefreshHistoryAsync(ct).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(1), _timeProvider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task RefreshStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var status = await _client.GetStatusAsync(ct).ConfigureAwait(false);
            _dispatch(() => ApplyStatus(status));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UiApiException ex)
        {
            _dispatch(() =>
            {
                Connected = false;
                ConnectionText = "Disconnected";
                SidebarStatusText = "Disconnected";
                SidebarDeviceText = "No UPS device";
                StatusError = ex.Message;
                TrayState = "disconnected";
            });
        }
    }

    private async Task RefreshHistoryAsync(CancellationToken ct = default)
    {
        try
        {
            var now = _timeProvider.GetUtcNow();
            var history = await _client
                .GetHistoryAsync(now - TimeSpan.FromHours(6), now, TimeSpan.FromMinutes(5), ct)
                .ConfigureAwait(false);
            var stats = await _client.GetHistoryStatsAsync(ct).ConfigureAwait(false);
            _dispatch(() =>
            {
                HistorySamples = history.Samples;
                HistoryError = string.Empty;
                HistoryStatsText = FormatStats(stats);
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UiApiException ex)
        {
            _dispatch(() => HistoryError = ex.Message);
        }
    }

    private void ApplyStatus(UiStatus status)
    {
        Connected = status.Connected;
        ConnectionText = !status.Connected
            ? "Disconnected"
            : status.Stale
                ? "Connected (stale)"
                : "Connected";
        StatusError = status.LastError ?? string.Empty;
        if (status.Device is { } device)
        {
            var firmware = device.Identity.Firmware is { Length: > 0 } value ? value : "unknown firmware";
            DeviceText = FormattableString.Invariant(
                $"{device.DriverDisplayName} · {firmware} · {device.Path}");
        }
        else
        {
            DeviceText = "No UPS device";
        }

        var sample = status.Sample;
        InputVoltageText = FormatNumber(sample?.InputVoltage, "0.0");
        InputFaultVoltageText = FormatNumber(sample?.InputFaultVoltage, "0.0");
        OutputVoltageText = FormatNumber(sample?.OutputVoltage, "0.0");
        LoadPercentText = sample?.LoadPercent is { } load
            ? load.ToString(CultureInfo.InvariantCulture)
            : EmptyValue;
        FrequencyText = FormatNumber(sample?.FrequencyHz, "0.0");
        BatteryVoltageText = FormatNumber(sample?.BatteryVoltage, "0.0");
        TemperatureText = FormatNumber(sample?.TemperatureC, "0.0");
        StatusTokensText = sample is null || sample.StatusTokens.Length == 0
            ? EmptyValue
            : string.Join(" · ", sample.StatusTokens.Select(UiText.StatusTokenLabel));

        var flags = sample?.Flags;
        var onBattery = flags?.OnBattery ?? false;
        var batteryLow = flags?.BatteryLow ?? false;
        var avrActive = flags?.AvrActive ?? false;
        var fault = flags?.Fault ?? false;
        var lineInteractive = flags?.LineInteractive ?? false;
        var selfTest = flags?.SelfTest ?? false;
        var shutdownActive = flags?.ShutdownActive ?? false;
        var beeperEnabled = flags?.BeeperEnabled ?? false;
        OnBattery = onBattery;
        BatteryLow = batteryLow;
        AvrActive = avrActive;
        Fault = fault;
        LineInteractive = lineInteractive;
        SelfTest = selfTest;
        ShutdownActive = shutdownActive;
        BeeperEnabled = beeperEnabled;
        CommunicationOk = status.Connected && !status.Stale;
        UtilityNormal = status.Connected && sample is not null && !onBattery;
        UpsNormal = status.Connected && sample is not null &&
            !onBattery && !batteryLow && !fault && !selfTest && !shutdownActive;
        AcFlowActive = status.Connected && sample is not null && !onBattery;
        BatteryFlowActive = status.Connected && sample is not null && onBattery;
        AcPathLabel = avrActive && AcFlowActive ? "AVR regulating" : "AC bypass";
        InverterStatusText = BatteryFlowActive ? "Active" : "Standby";
        FlowModeTitle = !status.Connected || sample is null
            ? "Waiting for UPS data"
            : onBattery
                ? batteryLow
                    ? "Output: Battery → inverter (battery low)"
                    : "Output: Battery → inverter"
                : avrActive
                    ? "Output: AC bypass with AVR regulation"
                    : "Output: AC bypass (utility power)";

        _policy = status.Policy;
        PolicyStateText = UiText.PolicyStateLabel(status.Policy.State);
        SidebarStatusText = FormattableString.Invariant($"{ConnectionText} - {PolicyStateText}");
        SidebarDeviceText = status.Device is { } d
            ? FormattableString.Invariant($"{d.DriverDisplayName} {d.Identity.Firmware ?? "?"}")
            : "No UPS device";
        TrayState = DetermineTrayState(status);
        UpdateCountdown();
    }

    private void UpdateCountdown()
    {
        var policy = _policy;
        if (policy is null || policy.State == "onMains")
        {
            OutageBannerVisible = false;
            OutageBannerText = string.Empty;
            return;
        }

        OutageBannerVisible = true;
        if (policy.ShutdownCommitted || policy.State == "shuttingDown" && policy.ShutdownScheduledAt is null)
        {
            OutageBannerText = "Shutdown has started";
            return;
        }

        if (policy.ShutdownDeadline is { } deadline)
        {
            var remaining = deadline - _timeProvider.GetUtcNow();
            if (remaining < TimeSpan.Zero)
            {
                remaining = TimeSpan.Zero;
            }

            OutageBannerText = FormattableString.Invariant(
                $"Mains outage — shutdown in {remaining.Minutes:00}:{remaining.Seconds:00}");
        }
        else
        {
            OutageBannerText = "Mains outage — running on battery";
        }
    }

    private static string DetermineTrayState(UiStatus status)
    {
        if (!status.Connected)
        {
            return "disconnected";
        }

        if (status.Sample?.Flags.Fault == true || status.Policy.State == "shuttingDown")
        {
            return "fault";
        }

        return status.Policy.State == "onBattery" || status.Sample?.Flags.OnBattery == true
            ? "onBattery"
            : "connected";
    }

    private void ApplyConfig(MecmonConfig config)
    {
        GraceSecondsText = config.Shutdown.OnBatteryGraceSeconds.ToString(CultureInfo.InvariantCulture);
        LowSecondsText = config.Shutdown.OnBatteryLowSeconds.ToString(CultureInfo.InvariantCulture);
        StayOffOutput = config.Shutdown.UpsOutput == UpsOutputMode.StayOff;
        UpsDelayMinutesText = config.Shutdown.UpsOutputDelayMinutes.ToString(CultureInfo.InvariantCulture);
        SampleIntervalText = config.Device.SampleIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        HttpEnabled = config.Api.Http.Enabled;
        HttpListen = config.Api.Http.Listen;
        ApiToken = config.Api.Token ?? string.Empty;
        DesktopNotifications = config.Notify.Desktop;
        SmtpEnabled = config.Notify.Smtp is not null;
        if (config.Notify.Smtp is { } smtp)
        {
            SmtpHost = smtp.Host ?? string.Empty;
            SmtpPortText = smtp.Port.ToString(CultureInfo.InvariantCulture);
            SmtpUseTls = smtp.UseTls;
            SmtpUsername = smtp.Username ?? string.Empty;
            SmtpPassword = smtp.Password ?? string.Empty;
            SmtpFrom = smtp.From ?? string.Empty;
            SmtpToText = string.Join(", ", smtp.To);
        }
        else
        {
            SmtpHost = string.Empty;
            SmtpPortText = "587";
            SmtpUseTls = true;
            SmtpUsername = string.Empty;
            SmtpPassword = string.Empty;
            SmtpFrom = string.Empty;
            SmtpToText = string.Empty;
        }

        Webhook = config.Notify.Webhook ?? string.Empty;
        NotifyEventsText = string.Join(", ", config.Notify.Events);
        SyslogEnabled = config.Log.Syslog?.Enabled ?? false;
        SyslogHost = config.Log.Syslog?.Host ?? "127.0.0.1";
        SyslogPortText = (config.Log.Syslog?.Port ?? 514).ToString(CultureInfo.InvariantCulture);
        SelectedSyslogProtocol = config.Log.Syslog?.Protocol == SyslogProtocol.Tcp ? "TCP" : "UDP";
        WindowsEventLogEnabled = config.Log.WindowsEventLog?.Enabled ?? false;
        WindowsEventLogSource = config.Log.WindowsEventLog?.Source ?? "mecmon";
        OpenTelemetryEnabled = config.Log.OpenTelemetry?.Enabled ?? false;
        OpenTelemetryEndpoint = config.Log.OpenTelemetry?.Endpoint ?? "http://127.0.0.1:4318/v1/logs";
    }

    private async Task SendCommandAsync(string id, int? minutes)
    {
        try
        {
            var response = await _client.SendCommandAsync(id, minutes).ConfigureAwait(false);
            var message = response.Status == "ok"
                ? string.IsNullOrWhiteSpace(response.Reason)
                    ? FormattableString.Invariant($"{UiText.CommandLabel(id)}: OK")
                    : FormattableString.Invariant($"{UiText.CommandLabel(id)}: OK ({response.Reason})")
                : string.IsNullOrWhiteSpace(response.Reason)
                    ? FormattableString.Invariant($"{UiText.CommandLabel(id)}: {response.Status}")
                    : FormattableString.Invariant($"{UiText.CommandLabel(id)}: {response.Status} — {response.Reason}");
            _dispatch(() => CommandMessage = message);
        }
        catch (UiApiException ex)
        {
            _dispatch(() => CommandMessage = ex.Message);
        }
    }

    private async Task RunTimedBatteryTestAsync()
    {
        if (!TryParseInt(MinutesText, out var minutes) || minutes is < 1 or > 99)
        {
            _dispatch(() => CommandMessage = "Battery test minutes must be between 1 and 99.");
            return;
        }

        await SendCommandAsync("battery_test_minutes", minutes).ConfigureAwait(false);
    }

    private Task RequestShutdownAsync()
    {
        _dispatch(() =>
        {
            _pendingConfirmation = "shutdown_os_and_ups";
            ConfirmationText = "Shutdown OS and UPS?\n\nThe UPS output turns back on when you press the UPS button or when mains power returns.";
            ConfirmationVisible = true;
        });
        return Task.CompletedTask;
    }

    private async Task ConfirmAsync()
    {
        var pending = _pendingConfirmation;
        _dispatch(() =>
        {
            _pendingConfirmation = null;
            ConfirmationVisible = false;
        });
        if (pending is null)
        {
            return;
        }

        await SendCommandAsync(pending, null).ConfigureAwait(false);
    }

    private Task CancelConfirmationAsync()
    {
        _dispatch(() =>
        {
            _pendingConfirmation = null;
            ConfirmationVisible = false;
        });
        return Task.CompletedTask;
    }

    private async Task SaveAndSendTestNotificationAsync(string channel)
    {
        if (!await SaveSettingsAsync().ConfigureAwait(false))
        {
            return;
        }

        await SendTestNotificationAsync(channel).ConfigureAwait(false);
    }

    private async Task SendTestNotificationAsync(string channel)
    {
        try
        {
            var result = await _client.SendTestNotificationAsync(channel).ConfigureAwait(false);
            var message = result.Ok
                ? FormattableString.Invariant($"Test notification ({channel}): OK")
                : string.IsNullOrWhiteSpace(result.Error)
                    ? FormattableString.Invariant($"Test notification ({channel}): failed")
                    : FormattableString.Invariant($"Test notification ({channel}): failed — {result.Error}");
            _dispatch(() => TestNotificationMessage = message);
        }
        catch (UiApiException ex)
        {
            _dispatch(() => TestNotificationMessage = ex.Message);
        }
    }

    private async Task EventLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await foreach (var apiEvent in _client.SubscribeEventsAsync(ct).ConfigureAwait(false))
                {
                    _dispatch(() =>
                    {
                        AddLiveEvent(apiEvent);
                        EventReceived?.Invoke(apiEvent);
                    });
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is UiApiException or IOException or InvalidOperationException)
            {
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), _timeProvider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    public string BuildLogCsv()
    {
        var builder = new StringBuilder();
        builder.AppendLine("Time,Severity,Module,Description");
        for (var i = 0; i < Events.Count; i++)
        {
            var item = Events[i];
            builder
                .Append(CsvField(item.Timestamp.ToString("O", CultureInfo.InvariantCulture)))
                .Append(',')
                .Append(CsvField(item.Severity))
                .Append(',')
                .Append(CsvField(item.Module))
                .Append(',')
                .Append(CsvField(item.Description))
                .AppendLine();
        }

        return builder.ToString();
    }

    public string BuildLogJson()
    {
        var rows = new UiLogExportRow[Events.Count];
        for (var i = 0; i < Events.Count; i++)
        {
            var item = Events[i];
            rows[i] = new UiLogExportRow(
                item.Timestamp.ToString("O", CultureInfo.InvariantCulture),
                item.Severity,
                item.Module,
                item.Description);
        }

        return JsonSerializer.Serialize(rows, UiJsonContext.Default.UiLogExportRowArray);
    }

    public byte[] BuildLogXlsx()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddZipEntry(archive, "[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            AddZipEntry(archive, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            AddZipEntry(archive, "xl/workbook.xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Log" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            AddZipEntry(archive, "xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            AddZipEntry(archive, "xl/worksheets/sheet1.xml", BuildLogSheetXml());
        }

        return buffer.ToArray();
    }

    public void SetLogMessage(string message)
    {
        _dispatch(() => LogMessage = message);
    }

    public void SetSelectedLogDetails(string? detail)
    {
        _dispatch(() =>
        {
            LogSelectedDetail = detail ?? string.Empty;
            LogSelectedDetailVisible = !string.IsNullOrWhiteSpace(detail);
        });
    }

    private void ReloadLogPageFromFilters()
    {
        _logOffset = 0;
        _logQueryVersion++;
        _ = LoadEventsAsync();
    }

    private async Task NextLogPageAsync()
    {
        if (!_logHasNext)
        {
            return;
        }

        _logOffset += _selectedLogPageSize;
        await LoadEventsAsync().ConfigureAwait(false);
    }

    private async Task PreviousLogPageAsync()
    {
        if (!_logHasPrevious)
        {
            return;
        }

        _logOffset = Math.Max(0, _logOffset - _selectedLogPageSize);
        await LoadEventsAsync().ConfigureAwait(false);
    }

    private void ApplyLogPage(UiEventPage page)
    {
        var useUtc = string.Equals(_selectedLogTimeFormat, "UTC (ISO 8601)", StringComparison.Ordinal);
        Events.Clear();
        for (var i = 0; i < page.Events.Length; i++)
        {
            var item = page.Events[i];
            Events.Add(new UiEventItem(
                new UiEvent(item.Timestamp, item.Kind, item.Detail, null),
                useUtc));
        }

        _logTotal = page.Total;
        _logOffset = page.Offset;
        _logHasNext = page.HasMore;
        _logHasPrevious = page.Offset > 0;
        UpdateLogTexts();
        OnPropertyChanged(nameof(LogTimeHeader));
        OnPropertyChanged(nameof(LogSeverityHeader));
        OnPropertyChanged(nameof(LogModuleHeader));
        OnPropertyChanged(nameof(LogDescriptionHeader));
    }

    private void AddLiveEvent(UiEvent apiEvent)
    {
        if (_logOffset != 0)
        {
            return;
        }

        var useUtc = string.Equals(_selectedLogTimeFormat, "UTC (ISO 8601)", StringComparison.Ordinal);
        var item = new UiEventItem(apiEvent, useUtc);
        if (!MatchesLogFilters(item))
        {
            return;
        }

        for (var i = 0; i < Events.Count; i++)
        {
            if (string.Equals(Events[i].Key, item.Key, StringComparison.Ordinal))
            {
                return;
            }
        }

        if (string.Equals(_logSortColumn, "Time", StringComparison.Ordinal) && !_logSortDescending)
        {
            Events.Add(item);
        }
        else
        {
            Events.Insert(0, item);
        }

        _logTotal++;
        while (Events.Count > _selectedLogPageSize)
        {
            Events.RemoveAt(Events.Count - 1);
        }

        UpdateLogTexts();
    }

    private bool MatchesLogFilters(UiEventItem item)
    {
        var now = _timeProvider.GetUtcNow();
        var from = _selectedLogRange switch
        {
            "Last 24 hours" => now - TimeSpan.FromHours(24),
            "Last 30 days" => now - TimeSpan.FromDays(30),
            _ => now - TimeSpan.FromDays(7),
        };
        if (item.Timestamp < from || item.Timestamp > now.AddMinutes(1))
        {
            return false;
        }

        if (!string.Equals(_selectedLogSeverity, "All severities", StringComparison.Ordinal) &&
            !string.Equals(item.Severity, _selectedLogSeverity, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.Equals(_selectedLogModule, "All modules", StringComparison.Ordinal) &&
            !string.Equals(item.Module, _selectedLogModule, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_logSearchText))
        {
            var term = _logSearchText.Trim();
            if (!item.Description.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !item.Module.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !item.Severity.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void UpdateLogTexts()
    {
        LogEmpty = Events.Count == 0;
        LogCountText = _logTotal == 0
            ? "0 events"
            : FormattableString.Invariant(
                $"Showing {_logOffset + 1}-{_logOffset + Events.Count} of {_logTotal} events");
        var pageNumber = (_logOffset / Math.Max(1, _selectedLogPageSize)) + 1;
        var totalPages = Math.Max(1, (int)((_logTotal + _selectedLogPageSize - 1) / _selectedLogPageSize));
        LogPageText = FormattableString.Invariant($"Page {pageNumber} of {totalPages}");
    }

    private void SortLogs(object? parameter)
    {
        var column = parameter as string ?? "Time";
        if (string.Equals(_logSortColumn, column, StringComparison.Ordinal))
        {
            _logSortDescending = !_logSortDescending;
        }
        else
        {
            _logSortColumn = column;
            _logSortDescending = string.Equals(column, "Time", StringComparison.Ordinal);
        }

        OnPropertyChanged(nameof(LogTimeHeader));
        OnPropertyChanged(nameof(LogSeverityHeader));
        OnPropertyChanged(nameof(LogModuleHeader));
        OnPropertyChanged(nameof(LogDescriptionHeader));
        ReloadLogPageFromFilters();
    }

    private void ClearLogFilters(object? parameter)
    {
        _logSearchText = string.Empty;
        _selectedLogSeverity = "All severities";
        _selectedLogModule = "All modules";
        _selectedLogRange = "Last 7 days";
        OnPropertyChanged(nameof(LogSearchText));
        OnPropertyChanged(nameof(SelectedLogSeverity));
        OnPropertyChanged(nameof(SelectedLogModule));
        OnPropertyChanged(nameof(SelectedLogRange));
        ReloadLogPageFromFilters();
    }

    private void SaveLogPreset(object? parameter)
    {
        var name = _logPresetName.Trim();
        if (name.Length == 0)
        {
            LogMessage = "Enter a preset name.";
            return;
        }

        _logPresets[name] = new LogPreset(
            _logSearchText,
            _selectedLogSeverity,
            _selectedLogModule,
            _selectedLogRange);
        if (!LogPresetOptions.Contains(name))
        {
            LogPresetOptions.Add(name);
        }

        SelectedLogPreset = name;
        LogMessage = FormattableString.Invariant($"Saved preset '{name}'.");
    }

    private void ApplyLogPreset(object? parameter)
    {
        var name = _selectedLogPreset;
        if (string.IsNullOrWhiteSpace(name) || !_logPresets.TryGetValue(name, out var preset))
        {
            LogMessage = "Select a saved preset to apply.";
            return;
        }

        _logSearchText = preset.Search;
        _selectedLogSeverity = preset.Severity;
        _selectedLogModule = preset.Module;
        _selectedLogRange = preset.Range;
        OnPropertyChanged(nameof(LogSearchText));
        OnPropertyChanged(nameof(SelectedLogSeverity));
        OnPropertyChanged(nameof(SelectedLogModule));
        OnPropertyChanged(nameof(SelectedLogRange));
        LogMessage = FormattableString.Invariant($"Applied preset '{name}'.");
        ReloadLogPageFromFilters();
    }

    private string BuildLogSheetXml()
    {
        var builder = new StringBuilder();
        builder.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
        AppendLogRow(builder, 1, "Time", "Severity", "Module", "Description");
        for (var i = 0; i < Events.Count; i++)
        {
            var item = Events[i];
            AppendLogRow(
                builder,
                i + 2,
                item.Timestamp.ToString("O", CultureInfo.InvariantCulture),
                item.Severity,
                item.Module,
                item.Description);
        }

        builder.Append("</sheetData></worksheet>");
        return builder.ToString();
    }

    private static void AppendLogRow(StringBuilder builder, int row, params string[] values)
    {
        builder.Append(FormattableString.Invariant($"<row r=\"{row}\">"));
        var columns = new[] { "A", "B", "C", "D" };
        for (var i = 0; i < values.Length && i < columns.Length; i++)
        {
            builder.Append(FormattableString.Invariant(
                $"<c r=\"{columns[i]}{row}\" t=\"inlineStr\"><is><t>{EscapeXml(values[i])}</t></is></c>"));
        }

        builder.Append("</row>");
    }

    private static string EscapeXml(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
    }

    private static void AddZipEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private string LogHeader(string column)
    {
        if (!string.Equals(_logSortColumn, column, StringComparison.Ordinal))
        {
            return column;
        }

        return _logSortDescending ? FormattableString.Invariant($"{column} ▼") : FormattableString.Invariant($"{column} ▲");
    }

    private static string CsvField(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return value;
        }

        return FormattableString.Invariant($"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"");
    }

    private sealed record LogPreset(string Search, string Severity, string Module, string Range);

    private static string FormatNumber(double? value, string format)
    {
        return value is { } number
            ? number.ToString(format, CultureInfo.InvariantCulture)
            : EmptyValue;
    }

    private static string FormatStats(UiHistoryStats stats)
    {
        var oldest = stats.OldestSample is { } value
            ? value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "none";
        return FormattableString.Invariant(
            $"Samples: {stats.SampleCount} · Size: {stats.CurrentSizeBytes / 1024.0:0.0} KiB · Retention: {stats.EffectiveRetentionDays:0.0} days · Max: {stats.MaxSizeMb} MiB · Oldest: {oldest}");
    }

    private static string? NullIfBlank(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string[] ParseList(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts;
    }

    private static bool TryParseInt(string value, out int result)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }
}
