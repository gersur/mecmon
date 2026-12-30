using Avalonia;
using Avalonia.Media;

namespace Mecmon.Ui.Desktop;

public static class Program
{
    internal static DesktopLaunchOptions LaunchOptions { get; private set; } =
        new(false, null, null, null, null);

    [STAThread]
    public static void Main(string[] args)
    {
        LaunchOptions = DesktopLaunchOptions.Parse(args);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new FontManagerOptions { DefaultFamilyName = "Segoe UI" })
            .LogToTrace();
    }
}
