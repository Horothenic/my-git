namespace MyGit.Agents;

/// <summary>A pull request, as agents see it.</summary>
/// <param name="State">"open", "draft", "merged" or "closed".</param>
public sealed record AgentPullRequest(int Number, string Title, string Url, string Head, string Base, string State);

/// <summary>
/// GitHub, through the account signed in to My Git (the app provides it). Each method throws
/// <see cref="AgentToolException"/> with a reason the agent can act on (not signed in, not on GitHub, GitHub refused).
/// </summary>
public interface IAgentGitHub
{
    /// <summary>The repository's pull requests from its own branches, most recently updated first.</summary>
    Task<IReadOnlyList<AgentPullRequest>> ListPullRequestsAsync(string repositoryPath, CancellationToken cancellationToken);

    Task<AgentPullRequest> CreatePullRequestAsync(
        string repositoryPath, string head, string @base, string title, string body, bool draft, CancellationToken cancellationToken);

    Task SetBaseAsync(string repositoryPath, int number, string @base, CancellationToken cancellationToken);

    /// <param name="method">"merge", "squash" or "rebase".</param>
    Task MergeAsync(string repositoryPath, int number, string method, CancellationToken cancellationToken);
}

/// <summary>When My Git didn't give the server a way to GitHub.</summary>
internal sealed class NoGitHub : IAgentGitHub
{
    private static AgentToolException Unavailable() => new("My Git can't reach GitHub from here.");

    public Task<IReadOnlyList<AgentPullRequest>> ListPullRequestsAsync(string repositoryPath, CancellationToken cancellationToken) => throw Unavailable();

    public Task<AgentPullRequest> CreatePullRequestAsync(
        string repositoryPath, string head, string @base, string title, string body, bool draft, CancellationToken cancellationToken) => throw Unavailable();

    public Task SetBaseAsync(string repositoryPath, int number, string @base, CancellationToken cancellationToken) => throw Unavailable();

    public Task MergeAsync(string repositoryPath, int number, string method, CancellationToken cancellationToken) => throw Unavailable();
}
