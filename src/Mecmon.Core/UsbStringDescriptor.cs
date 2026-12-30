using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Mecmon.Core;

public static class UsbStringDescriptor
{
    private const byte DescriptorTypeString = 0x03;
    private const int MaxPayloadLength = 253;

    public static byte[] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var payload = Encoding.Unicode.GetBytes(text);
        if (payload.Length > MaxPayloadLength)
        {
            throw new ArgumentException("String descriptor payload is too long.", nameof(text));
        }

        var descriptor = new byte[payload.Length + 2];
        descriptor[0] = (byte)descriptor.Length;
        descriptor[1] = DescriptorTypeString;
        payload.CopyTo(descriptor, 2);
        return descriptor;
    }

    public static bool TryDecode(ReadOnlySpan<byte> descriptor, [NotNullWhen(true)] out string? text)
    {
        text = null;
        if (descriptor.Length < 2 || descriptor[1] != DescriptorTypeString)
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
