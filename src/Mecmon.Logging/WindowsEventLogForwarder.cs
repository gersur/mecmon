using System.ComponentModel;
using System.Runtime.InteropServices;
using Mecmon.Core;

namespace Mecmon.Logging;

public static partial class WindowsEventLogForwarder
{
    private const ushort EventLogError = 0x0001;
    private const ushort EventLogWarning = 0x0002;
    private const ushort EventLogInformation = 0x0004;
    private const uint DefaultEventId = 1000;

    public static Task SendAsync(WindowsEventLogConfig config, LogEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(entry);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows Event Log forwarding is only available on Windows.");
        }

        var source = string.IsNullOrWhiteSpace(config.Source) ? "mecmon" : config.Source.Trim();
        var type = entry.Severity switch
        {
            "Critical" => EventLogError,
            "Warning" => EventLogWarning,
            _ => EventLogInformation,
        };

        var handle = RegisterEventSourceW(0, source);
        if (handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot open the Windows Event Log source.");
        }

        var messagePointer = Marshal.StringToHGlobalUni(entry.Message);
        var stringsPointer = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(stringsPointer, messagePointer);
            if (!ReportEventW(
                    handle,
                    type,
                    0,
                    DefaultEventId,
                    0,
                    1,
                    0,
                    stringsPointer,
                    0))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot write to the Windows Event Log.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(stringsPointer);
            Marshal.FreeHGlobal(messagePointer);
            DeregisterEventSource(handle);
        }

        return Task.CompletedTask;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "RegisterEventSourceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint RegisterEventSourceW(nint computerName, string sourceName);

    [LibraryImport("advapi32.dll", EntryPoint = "ReportEventW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReportEventW(
        nint eventLog,
        ushort type,
        ushort category,
        uint eventId,
        nint userSid,
        ushort numStrings,
        uint dataSize,
        nint strings,
        nint rawData);

    [LibraryImport("advapi32.dll", EntryPoint = "DeregisterEventSource")]
    private static partial void DeregisterEventSource(nint eventLog);
}
