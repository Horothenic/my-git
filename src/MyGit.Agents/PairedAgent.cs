namespace MyGit.Agents;

/// <summary>What a paired agent may do. Each level includes the ones before it.</summary>
public enum AgentLevel
{
    /// <summary>Look only: status, diffs, history, branches, stacks.</summary>
    Read = 0,

    /// <summary>Also change this computer's repositories: stage, commit, branch, switch, stash.</summary>
    Local = 1,

    /// <summary>Also act on GitHub (push, delete there, pull requests); the critical ones still ask in the app first.</summary>
    Outward = 2,
}

/// <summary>An agent that was given a token. Only the token's hash is kept; the token itself is shown once.</summary>
/// <param name="Id">Stable id, for the activity log and revoking.</param>
/// <param name="Name">What the user called it, e.g. "desk-pc Claude Code".</param>
/// <param name="TokenHash">SHA-256 of the token, as lowercase hex.</param>
public sealed record PairedAgent(string Id, string Name, AgentLevel Level, string TokenHash, DateTimeOffset PairedAt)
{
    public bool Allows(AgentLevel level) => Level >= level;
}
