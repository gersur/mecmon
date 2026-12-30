using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Mecmon.Core;
using Microsoft.Win32.SafeHandles;

namespace Mecmon.Transport;

[SupportedOSPlatform("linux")]
public sealed class LinuxUsbfsTransport : IHidTransport
{
    private const byte StandardDeviceInRequestType = 0x80;
    private const byte GetDescriptorRequest = 0x06;
    private const ushort StringDescriptorType = 0x0300;
    private const ushort EnglishLanguageId = 0x0409;
    private const uint ControlTimeoutMilliseconds = 1000;

    private static readonly nuint ControlIoctl = (nuint)(
        (3u << 30) |
        (0x55u << 8) |
        ((uint)Unsafe.SizeOf<LinuxUsbfsNative.UsbdevfsCtrltransfer>() << 16));

    private readonly SafeFileHandle _handle;
    private bool _disposed;

    public LinuxUsbfsTransport(DeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrWhiteSpace(device.Path);
        Device = device;
        try
        {
            _handle = File.OpenHandle(device.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpsTransportException(
                FormattableString.Invariant($"Cannot open USB device '{device.Path}'."),
                ex);
        }
    }

    public DeviceDescriptor Device { get; }

    public unsafe ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort wireLength, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (wireLength == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(wireLength), wireLength, "Wire length must not be zero.");
        }

        var buffer = new byte[wireLength];
        fixed (byte* pointer = buffer)
        {
            var transfer = new LinuxUsbfsNative.UsbdevfsCtrltransfer
            {
                RequestType = StandardDeviceInRequestType,
                Request = GetDescriptorRequest,
                Value = (ushort)(StringDescriptorType | index),
                Index = EnglishLanguageId,
                Length = wireLength,
                Timeout = ControlTimeoutMilliseconds,
                Data = (nint)pointer,
            };
            var transferred = LinuxUsbfsNative.ioctl(_handle, ControlIoctl, ref transfer);
            if (transferred < 0)
            {
                var error = Marshal.GetLastWin32Error();
                throw new UpsTransportException(
                    FormattableString.Invariant($"USBDEVFS_CONTROL failed for index 0x{index:X2} (errno {error})."),
                    new Win32Exception(error));
            }

            return ValueTask.FromResult(transferred >= buffer.Length ? buffer : buffer[..transferred]);
        }
    }

    public ValueTask<byte[]> GetFeatureReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException("HID report transfers are not supported.");
    }

    public ValueTask SetFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        throw new NotSupportedException("HID report transfers are not supported.");
    }

    public ValueTask<byte[]> ReadInputReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException("HID report transfers are not supported.");
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _handle.Dispose();
        return ValueTask.CompletedTask;
    }
}
