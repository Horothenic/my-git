using Avalonia;
using Avalonia.Controls;
using MyGit.Core.Settings;

namespace MyGit.App.Views;

/// <summary>
/// Opens the main window the way it was closed: maximized (the default the first time), or at its last position and
/// size. A position that's on no screen anymore (a monitor unplugged) is left out, so the window still shows.
/// </summary>
public static class WindowPlacement
{
    public static void Remember(Window window, AppSettingsStore store)
    {
        var settings = store.Settings;
        if (settings.WindowWidth is { } width && settings.WindowHeight is { } height)
        {
            window.Width = Math.Max(window.MinWidth, width);
            window.Height = Math.Max(window.MinHeight, height);
        }

        // Not when it opens maximized: a set position then makes Restore come back screen-sized. Centered, the saved
        // size is what Restore goes back to.
        if (!settings.WindowMaximized && settings.WindowX is { } x && settings.WindowY is { } y &&
            window.Screens.ScreenFromPoint(new PixelPoint(x + 40, y + 20)) is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(x, y);
        }

        if (settings.WindowMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }

        // The size and place to come back to when it isn't maximized (what Restore goes back to).
        PixelPoint? position = null;
        Size? size = null;
        void Track()
        {
            if (window.WindowState == WindowState.Normal && window.IsVisible)
            {
                position = window.Position;
                size = window.ClientSize;
            }
        }

        window.Opened += (_, _) => Track();
        window.PositionChanged += (_, _) => Track();
        window.SizeChanged += (_, _) => Track();
        // Restoring from maximized: the state changes after the move and resize, so look again once it settles.
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(Track, Avalonia.Threading.DispatcherPriority.Background);
            }
        };

        window.Closing += (_, _) =>
        {
            Track();
            settings.WindowMaximized = window.WindowState is WindowState.Maximized or WindowState.FullScreen;
            if (position is { } at && size is { } normal)
            {
                settings.WindowX = at.X;
                settings.WindowY = at.Y;
                settings.WindowWidth = normal.Width;
                settings.WindowHeight = normal.Height;
            }

            store.Save();
        };
    }
}
