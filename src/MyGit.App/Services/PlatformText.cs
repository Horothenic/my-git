namespace MyGit.App.Services;

/// <summary>Words that differ per system: what Windows calls Explorer and Recycle Bin, a Mac calls Finder and Trash.</summary>
public static class PlatformText
{
    /// <summary>The menu item that shows a file or folder in the system's file manager.</summary>
    public static string ShowInFiles { get; } = Hotkeys.IsMac ? "Show in Finder" : "Show in Explorer";

    /// <summary>Where discarded new files go, as in "moved to {Trash}".</summary>
    public static string Trash { get; } = Hotkeys.IsMac ? "the Trash" : "the Recycle Bin";

    public static string DiscardAllTip => $"Discard everything: staged and unstaged changes, new files and hidden ones (new files go to {Trash})";

    public static string RepositoriesTip => $"Your repositories ({Hotkeys.Show("Ctrl+R")}). {Hotkeys.Show("Ctrl+1")}…9 opens them by their place in the list.";

    public static string BranchesTip => $"Your branches, and GitHub's ({Hotkeys.Show("Ctrl+B")})";

    public static string ReorderTip => $"Drag to reorder (or {Hotkeys.Show("Alt+↑ ↓")})";

    public static string FileKeysHint => $"The file keys ({Hotkeys.Show("Enter")}, {Hotkeys.Show("Ctrl+A")}, {Hotkeys.Show("Delete")}, H) work in the Changes tab's file lists.";
}
