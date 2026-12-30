using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Mecmon.Core;

namespace Mecmon.Platform;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsBalloonNotifier : IUserNotifier, IDisposable
{
    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;
    private const uint NiifError = 0x00000003;

    private readonly object _gate = new();
    private nint _window;
    private nint _icon;
    private bool _iconAdded;
    private bool _disposed;

    public ValueTask NotifyAsync(UserNotification notification, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows tray notifications are only available on Windows.");
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureIcon();
            ShowBalloon(notification);
        }

        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_iconAdded && _window != 0)
            {
                var data = new NotifyIconData
                {
                    CbSize = (uint)Unsafe.SizeOf<NotifyIconData>(),
                    HWnd = _window,
                    UId = 1,
                };
                _ = ShellNotifyIcon(NimDelete, ref data);
            }

            if (_window != 0)
            {
                _ = DestroyWindow(_window);
                _window = 0;
            }

            _iconAdded = false;
            _icon = 0;
        }
    }

    private void EnsureIcon()
    {
        if (_window == 0)
        {
            _window = CreateWindowExW(
                0,
                "STATIC",
                "mecmon",
                0,
                0,
                0,
                0,
                0,
                new nint(-3),
                0,
                GetModuleHandleW(0),
                0);
            if (_window == 0)
            {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    "Cannot create the notification window.");
            }
        }

        if (_iconAdded)
        {
            return;
        }

        _icon = LoadIconW(0, new nint(32512));
        if (_icon == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot load the tray icon.");
        }

        var data = new NotifyIconData
        {
            CbSize = (uint)Unsafe.SizeOf<NotifyIconData>(),
            HWnd = _window,
            UId = 1,
            UFlags = NifIcon | NifTip,
            HIcon = _icon,
        };
        data.SzTip.Set("mecmon");
        if (!ShellNotifyIcon(NimAdd, ref data))
        {
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                "Cannot add the tray icon.");
        }

        _iconAdded = true;
    }

    private void ShowBalloon(UserNotification notification)
    {
        var data = new NotifyIconData
        {
            CbSize = (uint)Unsafe.SizeOf<NotifyIconData>(),
            HWnd = _window,
            UId = 1,
            UFlags = NifInfo,
            TimeoutOrVersion = 5000,
            InfoFlags = notification.Severity switch
            {
                UserNotificationSeverity.Critical => NiifError,
                UserNotificationSeverity.Warning => NiifWarning,
                _ => NiifInfo,
            },
        };
        data.SzInfoTitle.Set(notification.Title);
        data.SzInfo.Set(notification.Message);
        if (!ShellNotifyIcon(NimModify, ref data))
        {
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                "Cannot show the tray balloon.");
        }
    }

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint param);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static partial nint GetModuleHandleW(nint moduleName);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")]
    private static partial nint LoadIconW(nint instance, nint iconName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [InlineArray(128)]
    private struct TipBuffer
    {
        private ushort _element;

        public void Set(string value)
        {
            var span = MemoryMarshal.Cast<ushort, char>(MemoryMarshal.CreateSpan(ref _element, 128));
            span.Clear();
            var count = Math.Min(value.Length, 127);
            value.AsSpan(0, count).CopyTo(span);
        }
    }

    [InlineArray(256)]
    private struct InfoBuffer
    {
        private ushort _element;

        public void Set(string value)
        {
            var span = MemoryMarshal.Cast<ushort, char>(MemoryMarshal.CreateSpan(ref _element, 256));
            span.Clear();
            var count = Math.Min(value.Length, 255);
            value.AsSpan(0, count).CopyTo(span);
        }
    }

    [InlineArray(64)]
    private struct TitleBuffer
    {
        private ushort _element;

        public void Set(string value)
        {
            var span = MemoryMarshal.Cast<ushort, char>(MemoryMarshal.CreateSpan(ref _element, 64));
            span.Clear();
            var count = Math.Min(value.Length, 63);
            value.AsSpan(0, count).CopyTo(span);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconData
    {
        public uint CbSize;
        public nint HWnd;
        public uint UId;
        public uint UFlags;
        public uint UCallbackMessage;
        public nint HIcon;
        public TipBuffer SzTip;
        public uint DwState;
        public uint DwStateMask;
        public InfoBuffer SzInfo;
        public uint TimeoutOrVersion;
        public TitleBuffer SzInfoTitle;
        public uint InfoFlags;
        public Guid GuidItem;
        public nint HBalloonIcon;
    }
}
