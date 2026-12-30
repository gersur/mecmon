using System.Text;
using Mecmon.Core;

namespace Mecmon.Driver.Tests;

internal static class TestProtocol
{
    public const ushort ProductIndex = 0x01;
    public const ushort StatusIndex = 0x03;
    public const ushort SelfTestShortIndex = 0x04;
    public const ushort SelfTestDeepIndex = 0x05;
    public const ushort TimedSelfTestIndex = 0x06;
    public const ushort BuzzerIndex = 0x07;
    public const ushort CancelIndex = 0x0b;
    public const ushort FirmwareIndex = 0x0c;
    public const ushort DescriptorLength = 0x66;

    public const string Product = "MEC0003";
    public const string FirmwareV38 = "#                           V3.8      \r";
    public const string Q1Nominal = "(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000\r";
    public const string Q1SelfTestRunning = "(237.0 000.0 220.0 047 50.0 13.4 29.0 10001100";
    public const string Q1SelfTestEnded = "(237.0 000.0 220.0 047 50.0 13.4 29.0 10001000";
    public const string Q1ShutdownActive = "(237.0 000.0 237.0 037 50.0 13.4 29.0 00101010";
    public const string Q1AllZero = "(000.0 000.0 000.0 000 00.0 00.0 00.0 00000000";
    public const string Q1Quirk = "(\u000404.0 000.0 104.0 037 50.0 13.4 29.0 00101000";
    public const string NoAck = "UPS No Ack";

    public static DeviceDescriptor Mec0003Device { get; } = new(
        @"\\?\hid#vid_0001&pid_0000#test",
        0x0001,
        0x0000,
        Product,
        null,
        TransportKind.Hid);

    public static byte[] Descriptor(string text)
    {
        var payload = Encoding.Unicode.GetBytes(text);
        var descriptor = new byte[payload.Length + 2];
        descriptor[0] = checked((byte)descriptor.Length);
        descriptor[1] = 0x03;
        payload.CopyTo(descriptor, 2);
        return descriptor;
    }

    public static string FormatUnexpectedIndex(ushort index)
    {
        return FormattableString.Invariant($"Unexpected string descriptor index 0x{index:X2}.");
    }
}

internal sealed class FakeHidTransport : IHidTransport
{
    private readonly Func<ushort, ushort, byte[]>? _handler;
    private readonly Dictionary<ushort, byte[]> _responses = [];
    private byte[]? _defaultResponse;

    public FakeHidTransport(DeviceDescriptor device)
    {
        Device = device;
    }

    public FakeHidTransport(DeviceDescriptor device, Func<ushort, ushort, byte[]> handler)
        : this(device)
    {
        _handler = handler;
    }

    public DeviceDescriptor Device { get; }

    public List<(ushort Index, ushort Length)> Requests { get; } = [];

    public int DisposeCount { get; private set; }

    public bool Disposed => DisposeCount > 0;

    public FakeHidTransport With(ushort index, string text)
    {
        _responses[index] = TestProtocol.Descriptor(text);
        return this;
    }

    public FakeHidTransport WithDefault(string text)
    {
        _defaultResponse = TestProtocol.Descriptor(text);
        return this;
    }

    public ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort wireLength, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add((index, wireLength));

        if (_handler is not null)
        {
            return ValueTask.FromResult(_handler(index, wireLength));
        }

        if (_responses.TryGetValue(index, out var response))
        {
            return ValueTask.FromResult(response);
        }

        if (_defaultResponse is not null)
        {
            return ValueTask.FromResult(_defaultResponse);
        }

        throw new InvalidOperationException(TestProtocol.FormatUnexpectedIndex(index));
    }

    public ValueTask<byte[]> GetFeatureReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask SetFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask<byte[]> ReadInputReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }
}

internal sealed class SerialOnlyTransport : ISerialTransport
{
    public SerialOnlyTransport(DeviceDescriptor device)
    {
        Device = device;
    }

    public DeviceDescriptor Device { get; }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask<byte[]> ReadUntilAsync(byte terminator, TimeSpan timeout, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
