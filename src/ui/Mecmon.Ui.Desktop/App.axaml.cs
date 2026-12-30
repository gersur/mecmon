using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Mecmon.Core;
using Mecmon.Daemon;
using Mecmon.Platform;
using Mecmon.Ui;

namespace Mecmon.Ui.Desktop;

public partial class App : Application, IDisposable
{
    private DesktopLaunchOptions _options = new(false, null, null, null, null);
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindow? _window;
    private MainViewModel? _viewModel;
    private TrayIcon? _tray;
    private NativeMenuItem? _autostartItem;
    private DaemonHost? _host;
    private CancellationTokenSource? _hostCts;
    private WindowsBalloonNotifier? _balloonNotifier;
    private LinuxNotifySendNotifier? _linuxNotifier;
    private HttpDesktopClient? _httpDesktopClient;
    private bool _exiting;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        _desktop = desktop;
        _options = Program.LaunchOptions;
        var client = CreateClient();
        var viewModel = new MainViewModel(
            client,
            action => Dispatcher.UIThread.Post(action),
            themeChanged: ApplyTheme);
        _viewModel = viewModel;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        if (!OperatingSystem.IsWindows())
        {
            _linuxNotifier = new LinuxNotifySendNotifier();
            viewModel.EventReceived += OnEventReceived;
        }

        var window = new MainWindow
        {
            DataContext = viewModel,
        };
        _window = window;
        window.Closing += OnWindowClosing;
        CreateTray(viewModel);

        if (OperatingSystem.IsWindows())
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!_options.StartMinimized)
            {
                window.Show();
            }
        }
        else
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = window;
            window.Show();
        }

        desktop.Exit += (_, _) => Cleanup();
        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyTheme(UiThemePreference preference)
    {
        RequestedThemeVariant = preference switch
        {
            UiThemePreference.Light => ThemeVariant.Light,
            UiThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    private IUpsClient CreateClient()
    {
        if (OperatingSystem.IsWindows())
        {
            return CreateInProcessClient();
        }

        _httpDesktopClient = HttpDesktopClient.Create(_options);
        return _httpDesktopClient.Client;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private InProcessUpsClient CreateInProcessClient()
    {
        var paths = PlatformPaths.ForCurrentPlatform();
        _balloonNotifier = new WindowsBalloonNotifier();
        var host = new DaemonHost(paths, _options.ConfigPath, userNotifier: _balloonNotifier);
        _host = host;
        _hostCts = new CancellationTokenSource();
        _ = Task.Run(() => host.RunAsync(_hostCts.Token));
        return new InProcessUpsClient(host);
    }

    private void CreateTray(MainViewModel viewModel)
    {
        var menu = new NativeMenu();
        var showItem = new NativeMenuItem("Show");
        showItem.Click += (_, _) => ShowMainWindow();
        menu.Items.Add(showItem);
        if (OperatingSystem.IsWindows())
        {
            _autostartItem = CreateAutostartItem();
            menu.Items.Add(_autostartItem);
        }

        menu.Items.Add(new NativeMenuItemSeparator());
        var exitItem = new NativeMenuItem("Exit");
        exitItem.Click += (_, _) => ExitApplication();
        menu.Items.Add(exitItem);

        var tray = new TrayIcon
        {
            Icon = LoadTrayIcon(viewModel.TrayState),
            ToolTipText = "mecmon",
            Menu = menu,
            IsVisible = true,
        };
        tray.Clicked += (_, _) => ShowMainWindow();
        _tray = tray;
        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static NativeMenuItem CreateAutostartItem()
    {
        var item = new NativeMenuItem("Start with Windows")
        {
            IsChecked = WindowsAutostart.IsEnabled(),
        };
        item.Click += (_, _) =>
        {
            var enabled = !WindowsAutostart.IsEnabled();
            WindowsAutostart.SetEnabled(enabled);
            item.IsChecked = enabled;
        };
        return item;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.TrayState) || _tray is null || _viewModel is null)
        {
            return;
        }

        var state = _viewModel.TrayState;
        var connection = _viewModel.ConnectionText;
        var policy = _viewModel.PolicyStateText;
        Dispatcher.UIThread.Post(() =>
        {
            if (_tray is null)
            {
                return;
            }

            _tray.Icon = LoadTrayIcon(state);
            _tray.ToolTipText = FormattableString.Invariant($"mecmon — {connection} — {policy}");
        });
    }

    private void OnEventReceived(UiEvent apiEvent)
    {
        if (_linuxNotifier is null || _viewModel is null || !_viewModel.ShouldDisplayDesktopEvent(apiEvent))
        {
            return;
        }

        var severity = apiEvent.Kind switch
        {
            "battery_low" or "shutdown_scheduled" or "shutdown_started" or "ups_fault" => UserNotificationSeverity.Critical,
            "power_lost" => UserNotificationSeverity.Warning,
            _ => UserNotificationSeverity.Info,
        };
        var label = UiText.EventLabel(apiEvent.Kind);
        var message = string.IsNullOrWhiteSpace(apiEvent.Detail) ? label : FormattableString.Invariant($"{label}: {apiEvent.Detail}");
        _ = SendLinuxNotificationAsync(_linuxNotifier, new UserNotification(
            apiEvent.Timestamp,
            apiEvent.Kind,
            FormattableString.Invariant($"mecmon: {label}"),
            message,
            severity));
    }

    private static async Task SendLinuxNotificationAsync(
        LinuxNotifySendNotifier notifier,
        UserNotification notification)
    {
        try
        {
            await notifier.NotifyAsync(notification).ConfigureAwait(false);
        }
        catch (PlatformNotSupportedException)
        {
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exiting || !OperatingSystem.IsWindows() || _tray is null)
        {
            return;
        }

        e.Cancel = true;
        _window?.Hide();
    }

    private void ShowMainWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
    }

    private void ExitApplication()
    {
        _exiting = true;
        _window?.Close();
        _desktop?.Shutdown();
    }

    private void Cleanup()
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.EventReceived -= OnEventReceived;
            _viewModel.Dispose();
        }

        _tray?.Dispose();
        _tray = null;
        if (_hostCts is not null)
        {
            _hostCts.Cancel();
            _hostCts.Dispose();
        }

        if (OperatingSystem.IsWindows())
        {
            DisposeWindowsNotifier();
        }

        _httpDesktopClient?.Dispose();
        _host?.Dispose();
        _autostartItem = null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void DisposeWindowsNotifier()
    {
        _balloonNotifier?.Dispose();
        _balloonNotifier = null;
    }

    public void Dispose()
    {
        Cleanup();
        GC.SuppressFinalize(this);
    }

    private static WindowIcon LoadTrayIcon(string state)
    {
        var asset = state switch
        {
            "onBattery" => "mecmon-amber.ico",
            "fault" => "mecmon-red.ico",
            "disconnected" => "mecmon-gray.ico",
            _ => "mecmon-green.ico",
        };
        using var stream = AssetLoader.Open(new Uri(FormattableString.Invariant(
            $"avares://Mecmon.Ui.Desktop/Assets/{asset}")));
        return new WindowIcon(stream);
    }
}
