using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Mecmon.Drivers.Mec0003;

internal static class DescriptorDecoder
{
    private const byte StringDescriptorType = 0x03;

    public static bool TryDecode(ReadOnlySpan<byte> descriptor, [NotNullWhen(true)] out string? text)
    {
        text = null;
        if (descriptor.Length < 2 || descriptor[1] != StringDescriptorType)
        {
            return false;
        }

        var length = descriptor[0];
        if (length < 2 || length > descriptor.Length || ((length - 2) & 1) != 0)
        {
            return false;
        }

        var payload = descriptor[2..length];
        text = payload.IsEmpty
            ? string.Empty
            : Encoding.Unicode.GetString(payload).Trim('\0', '\r', '\n', ' ', '\t');
        return true;
    }
}
