using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace MyGit.App.Services;

/// <summary>
/// Asks for the user's attention without taking focus: on Windows the taskbar button flashes until My Git is brought to
/// the front. Nothing happens when the window is already in front (or on other systems).
/// </summary>
public static class WindowAttention
{
    private const uint FlashAll = 0x3;
    private const uint FlashUntilForeground = 0xC;

    public static void Request(Window window)
    {
        if (window.IsActive || !OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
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
}
