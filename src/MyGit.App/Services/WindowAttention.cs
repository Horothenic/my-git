using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace MyGit.App.Services;

/// <summary>
/// Asks for the user's attention without taking focus: on Windows the taskbar button flashes until My Git is brought to
/// the front; on a Mac its Dock icon bounces until then. Nothing happens when the window is already in front.
/// </summary>
public static class WindowAttention
{
    private const uint FlashAll = 0x3;
    private const uint FlashUntilForeground = 0xC;
    private const nint MacCriticalRequest = 0;

    public static void Request(Window window)
    {
        if (window.IsActive)
        {
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            // [NSApp requestUserAttention:NSCriticalRequest]
            var app = SendMessage(GetClass("NSApplication"), GetSelector("sharedApplication"));
            SendMessage(app, GetSelector("requestUserAttention:"), MacCriticalRequest);
            return;
        }

        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
        {
            return;
        }

        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = handle,
            Flags = FlashAll | FlashUntilForeground,
        };
        FlashWindowEx(ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr GetSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendMessage(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendMessage(IntPtr receiver, IntPtr selector, nint argument);
}
