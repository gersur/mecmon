using Avalonia;
using Avalonia.Browser;

namespace Mecmon.Ui.Browser;

internal static class Program
{
    private static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>();
    }

    public static Task Main(string[] args)
    {
        return BuildAvaloniaApp().StartBrowserAppAsync("out");
    }
}
