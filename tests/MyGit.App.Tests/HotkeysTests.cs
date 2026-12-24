using MyGit.App.Services;

namespace MyGit.App.Tests;

public sealed class HotkeysTests
{
    [Theory]
    [InlineData("Ctrl+Shift+P", "⌘⇧P")]
    [InlineData("Alt+1 / 2 / 3", "⌥1 / 2 / 3")]
    [InlineData("Ctrl+Enter", "⌘↵")]
    [InlineData("Delete", "⌫")]
    [InlineData("F5", "F5")]
    public void Shortcuts_are_shown_the_way_each_system_writes_them(string shortcut, string onAMac) =>
        Assert.Equal(Hotkeys.IsMac ? onAMac : shortcut, Hotkeys.Show(shortcut));
}
