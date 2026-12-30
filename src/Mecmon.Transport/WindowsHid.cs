using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Mecmon.Core;
using Microsoft.Win32.SafeHandles;

namespace Mecmon.Transport;

[SupportedOSPlatform("windows")]
internal static partial class WindowsHidNative
{
    public const uint DigcfPresent = 0x00000002;
    public const uint DigcfDeviceInterface = 0x00000010;
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint ShareReadWrite = 0x00000003;
    public const uint OpenExisting = 3;
    public const uint ErrorNoMoreItems = 259;

    [StructLayout(LayoutKind.Sequential)]
    public struct SpDeviceInterfaceData
    {
        public uint CbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nuint Reserved;
    }

    [LibraryImport("hid.dll", SetLastError = true)]
    public static unsafe partial int HidD_GetProductString(SafeFileHandle device, char* buffer, uint bufferLength);

    [LibraryImport("hid.dll", SetLastError = true)]
    public static unsafe partial int HidD_GetIndexedString(
        SafeFileHandle device,
        uint stringIndex,
        byte* buffer,
        uint bufferLength);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", SetLastError = true)]
    public static partial nint SetupDiGetClassDevs(ref Guid classGuid, nint enumerator, nint hwndParent, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    public static partial int SetupDiEnumDeviceInterfaces(
        nint deviceInfoSet,
        nint deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
    public static partial int SetupDiGetDeviceInterfaceDetail(
        nint deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        nint deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        nint deviceInfoData);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    public static partial int SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsHidDeviceEnumerator : IDeviceEnumerator
{
    private static readonly Guid HidInterfaceClass = new("4d1e55b2-f16f-11cf-88cb-001111000030");

    public ValueTask<IReadOnlyList<DeviceDescriptor>> EnumerateAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var devices = new List<DeviceDescriptor>();
        var classGuid = HidInterfaceClass;
        var infoSet = WindowsHidNative.SetupDiGetClassDevs(
            ref classGuid,
            0,
            0,
            WindowsHidNative.DigcfPresent | WindowsHidNative.DigcfDeviceInterface);
        if (infoSet == new nint(-1))
        {
            throw CreateWin32Exception("SetupDiGetClassDevs");
        }

        try
        {
            for (uint index = 0; ; index++)
            {
                ct.ThrowIfCancellationRequested();
                var interfaceData = new WindowsHidNative.SpDeviceInterfaceData
                {
                    CbSize = (uint)Marshal.SizeOf<WindowsHidNative.SpDeviceInterfaceData>(),
                };
                if (WindowsHidNative.SetupDiEnumDeviceInterfaces(infoSet, 0, ref classGuid, index, ref interfaceData) == 0)
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == WindowsHidNative.ErrorNoMoreItems)
                    {
                        break;
                    }

                    throw new UpsTransportException(
                        FormattableString.Invariant($"SetupDiEnumDeviceInterfaces failed (Win32 error {error})."),
                        new Win32Exception(error));
                }

                var path = GetDevicePath(infoSet, ref interfaceData);
                if (path is null || !HidDevicePath.TryParseVidPid(path, out var vendorId, out var productId))
                {
                    continue;
                }

                var product = ReadProductString(path);
                if (product is null)
                {
                    continue;
                }

                devices.Add(new DeviceDescriptor(path, vendorId, productId, product, null, TransportKind.Hid));
            }
        }
        finally
        {
            _ = WindowsHidNative.SetupDiDestroyDeviceInfoList(infoSet);
        }

        return ValueTask.FromResult<IReadOnlyList<DeviceDescriptor>>(devices);
    }

    private static UpsTransportException CreateWin32Exception(string operation)
    {
        var error = Marshal.GetLastWin32Error();
        return new UpsTransportException(
            FormattableString.Invariant($"{operation} failed (Win32 error {error})."),
            new Win32Exception(error));
    }

    private static string? GetDevicePath(nint infoSet, ref WindowsHidNative.SpDeviceInterfaceData interfaceData)
    {
        _ = WindowsHidNative.SetupDiGetDeviceInterfaceDetail(infoSet, ref interfaceData, 0, 0, out var requiredSize, 0);
        if (requiredSize == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)requiredSize);
        try
        {
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (WindowsHidNative.SetupDiGetDeviceInterfaceDetail(
                    infoSet,
                    ref interfaceData,
                    buffer,
                    requiredSize,
                    out _,
                    0) == 0)
            {
                return null;
            }

            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static unsafe string? ReadProductString(string path)
    {
        using var handle = WindowsHidNative.CreateFile(
            path,
            WindowsHidNative.GenericRead | WindowsHidNative.GenericWrite,
            WindowsHidNative.ShareReadWrite,
            0,
            WindowsHidNative.OpenExisting,
            0,
            0);
        if (handle.IsInvalid)
        {
            return null;
        }

        Span<char> buffer = stackalloc char[128];
        fixed (char* pointer = buffer)
        {
            if (WindowsHidNative.HidD_GetProductString(handle, pointer, (uint)(buffer.Length * sizeof(char))) == 0)
            {
                return string.Empty;
            }
        }

        var terminator = buffer.IndexOf('\0');
        var length = terminator < 0 ? buffer.Length : terminator;
        return new string(buffer[..length]).Trim();
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsHidTransport : IHidTransport
{
    private readonly SafeFileHandle _handle;
    private bool _disposed;

    public WindowsHidTransport(DeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrWhiteSpace(device.Path);
        Device = device;
        _handle = WindowsHidNative.CreateFile(
            device.Path,
            WindowsHidNative.GenericRead | WindowsHidNative.GenericWrite,
            WindowsHidNative.ShareReadWrite,
            0,
            WindowsHidNative.OpenExisting,
            0,
            0);
        if (_handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            _handle.Dispose();
            var hint = error == 32
                ? " Another application (for example UPSmart) may hold the device exclusively."
                : string.Empty;
            throw new UpsTransportException(
                FormattableString.Invariant($"Cannot open HID device '{device.Path}' (Win32 error {error}).{hint}"),
                new Win32Exception(error));
        }
    }

    public DeviceDescriptor Device { get; }

    public unsafe ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort wireLength, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (wireLength is < 4 or > 255)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wireLength),
                wireLength,
                "Wire length must be between 4 and 255 bytes.");
        }

        var buffer = new byte[wireLength - 2];
        fixed (byte* pointer = buffer)
        {
            if (WindowsHidNative.HidD_GetIndexedString(_handle, index, pointer, (uint)buffer.Length) == 0)
            {
                var error = Marshal.GetLastWin32Error();
                throw new UpsTransportException(
                    FormattableString.Invariant($"HidD_GetIndexedString failed for index 0x{index:X2} (Win32 error {error})."),
                    new Win32Exception(error));
            }
        }

        var payloadLength = FindPayloadLength(buffer);
        var descriptor = new byte[payloadLength + 2];
        descriptor[0] = (byte)descriptor.Length;
        descriptor[1] = 0x03;
        buffer.AsSpan(0, payloadLength).CopyTo(descriptor.AsSpan(2));
        return ValueTask.FromResult(descriptor);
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

    private static int FindPayloadLength(byte[] buffer)
    {
        for (var i = 0; i + 1 < buffer.Length; i += 2)
        {
            if (buffer[i] == 0 && buffer[i + 1] == 0)
            {
                return i;
            }
        }

        return buffer.Length & ~1;
    }
}
