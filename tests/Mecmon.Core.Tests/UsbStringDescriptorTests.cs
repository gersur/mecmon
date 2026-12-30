using Mecmon.Core;

namespace Mecmon.Core.Tests;

public sealed class UsbStringDescriptorTests
{
    [Fact]
    public void Encode_and_decode_round_trip_text()
    {
        var encoded = UsbStringDescriptor.Encode("(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000\r");

        Assert.Equal(encoded.Length, encoded[0]);
        Assert.Equal(0x03, encoded[1]);
        var decoded = UsbStringDescriptor.TryDecode(encoded, out var text);
        Assert.True(decoded);
        Assert.Equal("(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000", text);
    }

    [Fact]
    public void Decode_trims_trailing_nul_cr_and_spaces()
    {
        var encoded = UsbStringDescriptor.Encode("V3.8 \r\0\0");

        var decoded = UsbStringDescriptor.TryDecode(encoded, out var text);

        Assert.True(decoded);
        Assert.Equal("V3.8", text);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x02 })]
    [InlineData(new byte[] { 0x04, 0x02, 0x00, 0x00 })]
    [InlineData(new byte[] { 0x05, 0x03, 0x00, 0x00 })]
    [InlineData(new byte[] { 0x03, 0x03, 0x00 })]
    [InlineData(new byte[] { 0x06, 0x03, 0x00, 0x00 })]
    public void Decode_rejects_malformed_descriptors(byte[] descriptor)
    {
        var decoded = UsbStringDescriptor.TryDecode(descriptor, out var text);

        Assert.False(decoded);
        Assert.Null(text);
    }

    [Fact]
    public void Encode_rejects_null_and_oversized_text()
    {
        Assert.Throws<ArgumentNullException>(() => UsbStringDescriptor.Encode(null!));
        Assert.Throws<ArgumentException>(() => UsbStringDescriptor.Encode(new string('x', 127)));
    }
}
