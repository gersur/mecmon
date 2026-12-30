using System.Runtime.InteropServices.JavaScript;
using Avalonia;
using Avalonia.Browser;
using Avalonia.Media;

namespace Mecmon.Ui.Browser;

internal static class Program
{
    private static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .With(new FontManagerOptions
            {
                DefaultFamilyName = "avares://Mecmon.Ui/Assets/Fonts#Selawik",
            });
    }

    public static async Task Main(string[] args)
    {
        await JSHost.ImportAsync("/mecmon.js", "./mecmon.js");
        await BuildAvaloniaApp().StartBrowserAppAsync("out");
    }
}
