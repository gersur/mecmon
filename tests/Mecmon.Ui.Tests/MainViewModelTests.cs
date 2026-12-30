using Mecmon.Core;
using Mecmon.Ui;
using Microsoft.Extensions.Time.Testing;

namespace Mecmon.Ui.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task Refresh_applies_live_readings_flags_tray_state_and_countdown()
    {
        var now = new FakeTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var client = new FakeUpsClient
        {
            Status = FakeUpsClient.CreateStatus(
                UpsFlags.OnBattery | UpsFlags.AvrActive,
                "onBattery",
                now.GetUtcNow().AddSeconds(65)),
        };
        using var viewModel = new MainViewModel(client, timeProvider: now);

        await viewModel.RefreshAsync();

        Assert.Equal("Connected", viewModel.ConnectionText);
        Assert.Equal("MEC0003 · V3.8 · fake://mec0003", viewModel.DeviceText);
        Assert.Equal("237.0", viewModel.InputVoltageText);
        Assert.Equal("0.0", viewModel.InputFaultVoltageText);
        Assert.Equal("237.0", viewModel.OutputVoltageText);
        Assert.Equal("37", viewModel.LoadPercentText);
        Assert.Equal("50.0", viewModel.FrequencyText);
        Assert.Equal("13.4", viewModel.BatteryVoltageText);
        Assert.Equal("29.0", viewModel.TemperatureText);
        Assert.Equal("Online", viewModel.StatusTokensText);
        Assert.True(viewModel.OnBattery);
        Assert.True(viewModel.AvrActive);
        Assert.False(viewModel.BatteryLow);
        Assert.True(viewModel.CommunicationOk);
        Assert.False(viewModel.UtilityNormal);
        Assert.False(viewModel.UpsNormal);
        Assert.False(viewModel.AcFlowActive);
        Assert.True(viewModel.BatteryFlowActive);
        Assert.Contains("Battery → inverter", viewModel.FlowModeTitle, StringComparison.Ordinal);
        Assert.Equal("Active", viewModel.InverterStatusText);
        Assert.Equal("Running on battery", viewModel.PolicyStateText);
        Assert.True(viewModel.OutageBannerVisible);
        Assert.Contains("01:05", viewModel.OutageBannerText, StringComparison.Ordinal);
        Assert.Equal("onBattery", viewModel.TrayState);
        Assert.Contains("Retention: 41.5 days", viewModel.HistoryStatsText, StringComparison.Ordinal);

        now.Advance(TimeSpan.FromSeconds(10));
        await viewModel.RefreshAsync();
        Assert.Contains("00:55", viewModel.OutageBannerText, StringComparison.Ordinal);

        client.Status = FakeUpsClient.CreateStatus(UpsFlags.None, "onMains", null);
        await viewModel.RefreshAsync();
        Assert.False(viewModel.OutageBannerVisible);
        Assert.Equal("On AC power", viewModel.PolicyStateText);
        Assert.Equal("connected", viewModel.TrayState);
        Assert.True(viewModel.UtilityNormal);
        Assert.True(viewModel.UpsNormal);
        Assert.True(viewModel.AcFlowActive);
        Assert.False(viewModel.BatteryFlowActive);
        Assert.Contains("AC bypass", viewModel.FlowModeTitle, StringComparison.Ordinal);
        Assert.Equal("Standby", viewModel.InverterStatusText);
    }

    [Fact]
    public async Task Refresh_loads_persisted_events_into_the_log()
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var client = new FakeUpsClient
        {
            RecentEvents =
            [
                new UiHistoryEvent(1, timestamp, "power_lost", "mains"),
                new UiHistoryEvent(2, timestamp.AddMinutes(1), "power_restored", null),
            ],
        };
        using var viewModel = new MainViewModel(client);
        Assert.True(viewModel.LogEmpty);

        await viewModel.RefreshAsync();

        Assert.False(viewModel.LogEmpty);
        Assert.Equal(2, viewModel.Events.Count);
        Assert.Contains("Mains power restored", viewModel.Events[0].Summary, StringComparison.Ordinal);
        Assert.Contains("Mains power lost", viewModel.Events[1].Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Log_filters_sort_and_export_csv()
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var client = new FakeUpsClient
        {
            RecentEvents =
            [
                new UiHistoryEvent(1, timestamp, "power_lost", "mains"),
                new UiHistoryEvent(2, timestamp.AddMinutes(1), "battery_low", null),
                new UiHistoryEvent(3, timestamp.AddMinutes(2), "shutdown_started", "manual; dry-run"),
            ],
        };
        using var viewModel = new MainViewModel(client);
        await viewModel.RefreshAsync();

        Assert.Equal(3, viewModel.Events.Count);
        Assert.Equal("shutdown_started", viewModel.Events[0].Kind);
        Assert.Equal("Critical", viewModel.Events[0].Severity);
        Assert.Equal("Shutdown", viewModel.Events[0].Module);

        viewModel.SelectedLogSeverity = "Critical";
        await viewModel.LoadEventsAsync();
        Assert.Equal(2, viewModel.Events.Count);
        viewModel.SelectedLogModule = "Battery";
        await viewModel.LoadEventsAsync();
        Assert.Single(viewModel.Events);
        Assert.Equal("battery_low", viewModel.Events[0].Kind);

        viewModel.ClearLogFiltersCommand.Execute(null);
        await viewModel.LoadEventsAsync();
        viewModel.LogSearchText = "mains";
        await viewModel.LoadEventsAsync();
        Assert.Single(viewModel.Events);
        viewModel.LogSearchText = string.Empty;
        await viewModel.LoadEventsAsync();

        viewModel.SortLogsCommand.Execute("Time");
        await viewModel.LoadEventsAsync();
        Assert.Equal("power_lost", viewModel.Events[0].Kind);
        viewModel.SortLogsCommand.Execute("Time");
        await viewModel.LoadEventsAsync();
        Assert.Equal("shutdown_started", viewModel.Events[0].Kind);

        var csv = viewModel.BuildLogCsv();
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Time,Severity,Module,Description", lines[0].Trim());
        Assert.Equal(4, lines.Length);
        Assert.Contains("Warning,Power,Mains power lost — mains", csv, StringComparison.Ordinal);
        Assert.Contains("\"severity\":\"Warning\"", viewModel.BuildLogJson(), StringComparison.Ordinal);
        var xlsx = viewModel.BuildLogXlsx();
        Assert.True(xlsx.Length > 100);
    }

    [Fact]
    public async Task Log_pagination_uses_server_page_and_time_format()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var events = new List<UiHistoryEvent>();
        for (var i = 0; i < 75; i++)
        {
            events.Add(new UiHistoryEvent(i + 1, now.AddMinutes(-i), "command_executed", FormattableString.Invariant($"cmd-{i}")));
        }

        var client = new FakeUpsClient { RecentEvents = [.. events] };
        var time = new FakeTimeProvider(now);
        using var viewModel = new MainViewModel(client, timeProvider: time);
        viewModel.SelectedLogPageSize = 50;
        await viewModel.LoadEventsAsync();

        Assert.Equal(50, viewModel.Events.Count);
        Assert.Contains("Showing 1-50 of 75 events", viewModel.LogCountText, StringComparison.Ordinal);
        Assert.Contains("Page 1 of 2", viewModel.LogPageText, StringComparison.Ordinal);
        await ((AsyncCommand)viewModel.NextLogPageCommand).ExecuteAsync();
        Assert.Equal(25, viewModel.Events.Count);
        Assert.Contains("Showing 51-75 of 75 events", viewModel.LogCountText, StringComparison.Ordinal);
        Assert.Contains("Page 2 of 2", viewModel.LogPageText, StringComparison.Ordinal);
        await ((AsyncCommand)viewModel.PreviousLogPageCommand).ExecuteAsync();
        Assert.Equal(50, viewModel.Events.Count);

        viewModel.SelectedLogTimeFormat = "UTC (ISO 8601)";
        await viewModel.LoadEventsAsync();
        Assert.EndsWith("Z", viewModel.Events[0].TimeText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_save_maps_fields_and_preserves_other_config()
    {
        var client = new FakeUpsClient
        {
            Config = new MecmonConfig
            {
                Shutdown = new ShutdownPolicyOptions { DryRun = true },
                History = new HistoryOptions { MaxSizeMb = 10, RetentionDays = 7 },
                Api = new ApiConfig { UnixSocket = "/tmp/custom.sock" },
            },
        };
        using var viewModel = new MainViewModel(client);

        await viewModel.LoadSettingsAsync();
        Assert.Equal("120", viewModel.GraceSecondsText);
        Assert.False(viewModel.HttpEnabled);
        Assert.False(viewModel.SmtpEnabled);

        viewModel.GraceSecondsText = "30";
        viewModel.LowSecondsText = "5";
        viewModel.StayOffOutput = false;
        viewModel.UpsDelayMinutesText = "2";
        viewModel.SampleIntervalText = "1";
        viewModel.HttpEnabled = true;
        viewModel.HttpListen = "127.0.0.1:9090";
        viewModel.ApiToken = "secret";
        viewModel.DesktopNotifications = false;
        viewModel.SmtpEnabled = true;
        viewModel.SmtpHost = "smtp.example.com";
        viewModel.SmtpPortText = "587";
        viewModel.SmtpUseTls = false;
        viewModel.SmtpUsername = "user";
        viewModel.SmtpPassword = "pass";
        viewModel.SmtpFrom = "mecmon@example.com";
        viewModel.SmtpToText = "ops@example.com, backup@example.com";
        viewModel.Webhook = "https://example.com/hook";
        viewModel.NotifyEventsText = "power_lost, battery_low";

        await viewModel.SaveSettingsAsync();

        var saved = Assert.IsType<MecmonConfig>(client.SavedConfig);
        Assert.Equal("Settings saved.", viewModel.SettingsMessage);
        Assert.Equal(30, saved.Shutdown.OnBatteryGraceSeconds);
        Assert.Equal(5, saved.Shutdown.OnBatteryLowSeconds);
        Assert.True(saved.Shutdown.DryRun);
        Assert.Equal(UpsOutputMode.Off, saved.Shutdown.UpsOutput);
        Assert.Equal(2, saved.Shutdown.UpsOutputDelayMinutes);
        Assert.Equal(1, saved.Device.SampleIntervalSeconds);
        Assert.True(saved.Api.Http.Enabled);
        Assert.Equal("127.0.0.1:9090", saved.Api.Http.Listen);
        Assert.Equal("secret", saved.Api.Token);
        Assert.Equal("/tmp/custom.sock", saved.Api.UnixSocket);
        Assert.False(saved.Notify.Desktop);
        Assert.Equal("smtp.example.com", saved.Notify.Smtp?.Host);
        Assert.Equal("ops@example.com", saved.Notify.Smtp?.To[0]);
        Assert.Equal("backup@example.com", saved.Notify.Smtp?.To[1]);
        Assert.False(saved.Notify.Smtp?.UseTls);
        Assert.Equal("https://example.com/hook", saved.Notify.Webhook);
        Assert.Equal(["power_lost", "battery_low"], saved.Notify.Events);
        Assert.Equal(10, saved.History.MaxSizeMb);
        Assert.Equal(7, saved.History.RetentionDays);
    }

    [Fact]
    public void Sidebar_can_be_hidden_and_pages_switch()
    {
        using var viewModel = new MainViewModel(new FakeUpsClient());

        Assert.True(viewModel.SidebarVisible);
        Assert.Equal(210, viewModel.SidebarWidth);
        Assert.True(viewModel.IsOverviewPage);
        Assert.Equal("Collapse sidebar", viewModel.SidebarButtonTooltip);

        viewModel.ToggleSidebarCommand.Execute(null);
        Assert.False(viewModel.SidebarVisible);
        Assert.True(viewModel.SidebarCollapsed);
        Assert.Equal(56, viewModel.SidebarWidth);
        Assert.Equal("Expand sidebar", viewModel.SidebarButtonTooltip);

        viewModel.SelectedNavItem = viewModel.NavItems[4];
        Assert.True(viewModel.IsLogPage);
        Assert.False(viewModel.IsOverviewPage);

        viewModel.ToggleSidebarCommand.Execute(null);
        Assert.True(viewModel.SidebarVisible);
        viewModel.ApplyResponsiveWidth(800);
        Assert.False(viewModel.SidebarVisible);
        viewModel.ApplyResponsiveWidth(1000);
        Assert.True(viewModel.SidebarVisible);
    }

    [Fact]
    public async Task Theme_defaults_to_auto_and_cycles_with_the_icon_button()
    {
        var themes = new List<UiThemePreference>();
        using var viewModel = new MainViewModel(new FakeUpsClient(), themeChanged: themes.Add);

        Assert.Equal(UiThemePreference.Auto, viewModel.ThemePreference);
        Assert.Equal("◐", viewModel.ThemeIconText);
        Assert.Contains("Auto (system)", viewModel.ThemeTooltip, StringComparison.Ordinal);

        await ExecuteAsync(viewModel.CycleThemeCommand);
        Assert.Equal(UiThemePreference.Light, viewModel.ThemePreference);
        Assert.Equal("☀", viewModel.ThemeIconText);
        await ExecuteAsync(viewModel.CycleThemeCommand);
        Assert.Equal(UiThemePreference.Dark, viewModel.ThemePreference);
        Assert.Equal("☾", viewModel.ThemeIconText);
        await ExecuteAsync(viewModel.CycleThemeCommand);
        Assert.Equal(UiThemePreference.Auto, viewModel.ThemePreference);
        Assert.Equal(
            [UiThemePreference.Light, UiThemePreference.Dark, UiThemePreference.Auto],
            themes);
    }

    [Fact]
    public async Task Smtp_editor_opens_and_saves_through_modal()
    {
        var client = new FakeUpsClient();
        using var viewModel = new MainViewModel(client);

        await ExecuteAsync(viewModel.OpenSmtpEditorCommand);
        Assert.True(viewModel.SmtpEditorVisible);
        viewModel.SmtpEnabled = true;
        viewModel.SmtpHost = "smtp.example.com";
        viewModel.SmtpFrom = "mecmon@example.com";
        viewModel.SmtpToText = "ops@example.com";

        await ExecuteAsync(viewModel.SaveSmtpEditorCommand);
        Assert.False(viewModel.SmtpEditorVisible);
        Assert.Equal("smtp.example.com", client.SavedConfig?.Notify.Smtp?.Host);

        await ExecuteAsync(viewModel.OpenSmtpEditorCommand);
        await ExecuteAsync(viewModel.CloseSmtpEditorCommand);
        Assert.False(viewModel.SmtpEditorVisible);
    }

    [Fact]
    public async Task Settings_reject_non_numeric_values_without_saving()
    {
        var client = new FakeUpsClient();
        using var viewModel = new MainViewModel(client);
        viewModel.GraceSecondsText = "soon";

        await viewModel.SaveSettingsAsync();

        Assert.Null(client.SavedConfig);
        Assert.Contains("whole numbers", viewModel.SettingsMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commands_require_shutdown_confirmation_and_report_results()
    {
        var client = new FakeUpsClient();
        using var viewModel = new MainViewModel(client);

        await ExecuteAsync(viewModel.ShutdownRequestCommand);
        Assert.True(viewModel.ConfirmationVisible);
        Assert.Contains("UPS output turns back on", viewModel.ConfirmationText, StringComparison.Ordinal);
        Assert.Empty(client.Commands);

        await ExecuteAsync(viewModel.ConfirmCommand);
        Assert.False(viewModel.ConfirmationVisible);
        var shutdown = Assert.Single(client.Commands);
        Assert.Equal("shutdown_os_and_ups", shutdown.Id);
        Assert.Null(shutdown.Minutes);
        Assert.Contains("Shutdown OS and UPS: OK", viewModel.CommandMessage, StringComparison.Ordinal);

        viewModel.MinutesText = "0";
        await ExecuteAsync(viewModel.BatteryTestMinutesCommand);
        Assert.Single(client.Commands);
        Assert.Contains("between 1 and 99", viewModel.CommandMessage, StringComparison.Ordinal);

        viewModel.MinutesText = "12";
        Assert.True(viewModel.LongTestWarningVisible);
        await ExecuteAsync(viewModel.BatteryTestMinutesCommand);
        Assert.Equal(2, client.Commands.Count);
        Assert.Equal(("battery_test_minutes", 12), client.Commands[1]);

        await ExecuteAsync(viewModel.TestSmtpCommand);
        Assert.Equal("smtp", client.LastTestChannel);
        Assert.Contains("Test notification (smtp): OK", viewModel.TestNotificationMessage, StringComparison.Ordinal);
    }

    private static Task ExecuteAsync(System.Windows.Input.ICommand command)
    {
        return ((AsyncCommand)command).ExecuteAsync();
    }
}
