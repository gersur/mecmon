using System.Net.Http;
using System.Net.Http.Headers;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Mecmon.Ui;

namespace Mecmon.Ui.Browser;

public partial class App : Application
{
    private MainViewModel? _viewModel;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            var origin = BrowserInterop.GetOrigin();
            var token = BrowserInterop.GetToken();
            var httpClient = new HttpClient
            {
                BaseAddress = new Uri(origin),
                Timeout = Timeout.InfiniteTimeSpan,
            };
            if (!string.IsNullOrWhiteSpace(token))
            {
                httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            var viewModel = new MainViewModel(
                new HttpUpsClient(httpClient),
                action => Dispatcher.UIThread.Post(action),
                themeChanged: ApplyTheme);
            _viewModel = viewModel;
            singleView.MainView = new MainView
            {
                DataContext = viewModel,
            };
        }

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
}
