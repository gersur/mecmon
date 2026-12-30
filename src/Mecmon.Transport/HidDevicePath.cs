using System.Globalization;

namespace Mecmon.Transport;

internal static class HidDevicePath
{
    public static bool TryParseVidPid(string path, out ushort vendorId, out ushort productId)
    {
        vendorId = 0;
        productId = 0;
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var vidIndex = path.IndexOf("vid_", StringComparison.OrdinalIgnoreCase);
        var pidIndex = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        if (vidIndex < 0 || pidIndex < 0)
        {
            return false;
        }

        if (TryParseHex4(path, vidIndex + 4, out var parsedVendor) &&
            TryParseHex4(path, pidIndex + 4, out var parsedProduct))
        {
            vendorId = parsedVendor;
            productId = parsedProduct;
            return true;
        }

        return false;
    }

    private static bool TryParseHex4(string path, int start, out ushort value)
    {
        value = 0;
        if (start < 0 || start + 4 > path.Length)
        {
            return false;
        }

        return ushort.TryParse(
            path.AsSpan(start, 4),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out value);
    }
}
