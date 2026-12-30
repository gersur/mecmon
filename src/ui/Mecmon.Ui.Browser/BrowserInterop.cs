using System.Runtime.InteropServices.JavaScript;

namespace Mecmon.Ui.Browser;

internal static partial class BrowserInterop
{
    [JSImport("getOrigin", "/mecmon.js")]
    internal static partial string GetOrigin();

    [JSImport("getToken", "/mecmon.js")]
    internal static partial string GetToken();
}
