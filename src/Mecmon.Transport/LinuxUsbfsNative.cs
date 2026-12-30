using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Mecmon.Transport;

[SupportedOSPlatform("linux")]
internal static partial class LinuxUsbfsNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct UsbdevfsCtrltransfer
    {
        public byte RequestType;
        public byte Request;
        public ushort Value;
        public ushort Index;
        public ushort Length;
        public uint Timeout;
        public nint Data;
    }

    [LibraryImport("libc", SetLastError = true)]
    public static partial int ioctl(SafeFileHandle fd, nuint request, ref UsbdevfsCtrltransfer data);
}
