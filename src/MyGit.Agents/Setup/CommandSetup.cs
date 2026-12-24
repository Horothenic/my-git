using Microsoft.Win32;

namespace MyGit.Agents.Setup;

/// <summary>Whether something My Git installs for agents is there.</summary>
public enum SetupState
{
    Missing,
    Ready,

    /// <summary>My Git's own, from another version or place: installing again puts it right.</summary>
    Old,

    /// <summary>Something else is in its place; My Git leaves it alone.</summary>
    SomeoneElses,
}

/// <summary>It couldn't be installed; the message says why.</summary>
public sealed class SetupException(string message) : Exception(message);

/// <summary>
/// Makes "mygit" work in a terminal. The program comes with the app and is updated with it: on a Mac a link in
/// ~/.local/bin points to it, on Windows its folder goes on your PATH. Neither needs an administrator.
/// </summary>
/// <param name="appFolder">The folder the app runs from.</param>
public sealed class CommandSetup(string appFolder, string home)
{
    private const string PathKey = "Environment";

    /// <summary>A folder of its own: next to MyGit it would be the same file name on a Mac or Windows disk.</summary>
    public string ProgramFolder { get; } = Path.Combine(appFolder, "cli");

    public string Program => Path.Combine(ProgramFolder, OperatingSystem.IsWindows() ? "mygit.exe" : "mygit");

    /// <summary>Not in a build of your own, unless the command was published next to it.</summary>
    public bool IsIncluded => File.Exists(Program);

    /// <summary>Where the link goes on a Mac.</summary>
    public string Link { get; } = Path.Combine(home, ".local", "bin", "mygit");

    public SetupState State()
    {
        if (OperatingSystem.IsWindows())
        {
            return Folders(ReadPath()).Any(IsProgramFolder) ? SetupState.Ready : SetupState.Missing;
        }

        var link = new FileInfo(Link);
        return link.LinkTarget is { } target
            ? target == Program ? SetupState.Ready : IsOurs(target) ? SetupState.Old : SetupState.SomeoneElses
            : link.Exists ? SetupState.SomeoneElses : SetupState.Missing;
    }

    public void Install()
    {
        if (!IsIncluded)
        {
            throw new SetupException("This build of My Git doesn't include the mygit command. The released app does.");
        }

        if (OperatingSystem.IsWindows())
        {
            if (State() != SetupState.Ready)
            {
                WritePath([.. Folders(ReadPath()), ProgramFolder]);
            }

            return;
        }

        // Opened straight from the download, a Mac runs the app from a temporary copy that's gone next time.
        if (Program.Contains("/AppTranslocation/", StringComparison.Ordinal))
        {
            throw new SetupException("Move My Git to Applications and open it from there first.");
        }

        if (State() == SetupState.SomeoneElses)
        {
            throw new SetupException($"{Link} is there already and isn't My Git's, so it was left alone.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Link)!);
        File.Delete(Link);
        File.CreateSymbolicLink(Link, Program);
    }

    /// <summary>My Git is being uninstalled from Windows: its folder comes off the PATH.</summary>
    public void Uninstall()
    {
        if (OperatingSystem.IsWindows() && State() == SetupState.Ready)
        {
            WritePath([.. Folders(ReadPath()).Where(folder => !IsProgramFolder(folder))]);
        }
    }

    // Any My Git's command, wherever that app was.
    private static bool IsOurs(string target) => target.EndsWith("/Contents/MacOS/cli/mygit", StringComparison.Ordinal);

    private bool IsProgramFolder(string folder) =>
        string.Equals(Path.TrimEndingDirectorySeparator(folder), ProgramFolder, StringComparison.OrdinalIgnoreCase);

    private static string[] Folders(string path) => path.Split(';', StringSplitOptions.RemoveEmptyEntries);

    // Read and written as it is, with its %variables%: Environment.SetEnvironmentVariable would write them filled in.
    private static string ReadPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        using var key = Registry.CurrentUser.OpenSubKey(PathKey);
        return key?.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
    }

    private static void WritePath(string[] folders)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(PathKey);
        key.SetValue("Path", string.Join(';', folders), RegistryValueKind.ExpandString);

        // Removing a variable that isn't there changes nothing, but tells Windows to read them again: terminals opened
        // from now on have it.
        Environment.SetEnvironmentVariable("MYGIT_PATH_CHANGED", null, EnvironmentVariableTarget.User);
    }
}
