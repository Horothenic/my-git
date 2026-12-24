namespace MyGit.Agents.Commands;

/// <summary>What the mygit command sends: the words typed after it, and the folder it was run in.</summary>
public sealed record CommandRequest(IReadOnlyList<string> Arguments, string? Folder = null);

/// <summary>What it gets back to print, and the exit code to end with (see <see cref="CommandExit"/>).</summary>
/// <param name="Waiting">The number to ask again with ("mygit wait 3") when it isn't there yet.</param>
public sealed record CommandResponse(int ExitCode, string Output, string Error = "", int? Waiting = null);

/// <summary>How a command ended, for scripts and agents. The mygit program adds one of its own: 4, My Git can't be reached.</summary>
public static class CommandExit
{
    public const int Done = 0;

    /// <summary>It was refused or didn't work.</summary>
    public const int Failed = 1;

    /// <summary>It was written wrong, so nothing was tried.</summary>
    public const int Usage = 2;

    /// <summary>Not there yet, usually because the user is being asked (see <see cref="CommandJobs"/>).</summary>
    public const int Waiting = 3;
}
