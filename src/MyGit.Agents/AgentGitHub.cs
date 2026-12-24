namespace MyGit.Agents;

/// <summary>A pull request, as agents see it.</summary>
/// <param name="State">"open", "draft", "merged" or "closed".</param>
/// <param name="HeadSha">The head branch's last commit on GitHub.</param>
public sealed record AgentPullRequest(int Number, string Title, string Url, string Head, string Base, string State, string? HeadSha = null);

/// <summary>A pull request with what's needed to work on it: its description, checks, reviews and comments.</summary>
/// <param name="ReviewDecision">"approved", "changes_requested", "review_required", or null when no review is needed.</param>
/// <param name="Mergeable">"mergeable", "conflicting" or "unknown".</param>
/// <param name="CheckState">All the checks as one: "none", "pending", "passed", "failed" or "cancelled".</param>
/// <param name="Threads">Conversations on lines of the changes.</param>
public sealed record AgentPullRequestDetails(
    int Number,
    string Title,
    string Url,
    string Head,
    string Base,
    string State,
    string Author,
    string Body,
    string? ReviewDecision,
    string Mergeable,
    string CheckState,
    IReadOnlyList<AgentCheck> Checks,
    IReadOnlyList<AgentReview> Reviews,
    IReadOnlyList<AgentComment> Comments,
    IReadOnlyList<AgentThread> Threads);

/// <param name="State">"pending", "passed", "failed", "skipped" or "cancelled".</param>
public sealed record AgentCheck(string Name, string State, string? Url);

public sealed record AgentReview(string Author, string State, string Body, DateTimeOffset? At);

public sealed record AgentComment(string Author, string Body, DateTimeOffset? At);

public sealed record AgentThread(string Path, int? Line, bool IsResolved, IReadOnlyList<AgentComment> Comments);

/// <summary>
/// GitHub, through the account signed in to My Git (the app provides it). Each method throws
/// <see cref="AgentToolException"/> with a reason the agent can act on (not signed in, not on GitHub, GitHub refused).
/// </summary>
public interface IAgentGitHub
{
    /// <summary>The repository's pull requests from its own branches, most recently updated first.</summary>
    Task<IReadOnlyList<AgentPullRequest>> ListPullRequestsAsync(string repositoryPath, CancellationToken cancellationToken);

    /// <summary>One pull request with its checks, reviews and comments.</summary>
    Task<AgentPullRequestDetails> GetPullRequestAsync(string repositoryPath, int number, CancellationToken cancellationToken);

    Task<AgentPullRequest> CreatePullRequestAsync(
        string repositoryPath, string head, string @base, string title, string body, bool draft, CancellationToken cancellationToken);

    Task SetBaseAsync(string repositoryPath, int number, string @base, CancellationToken cancellationToken);

    /// <param name="method">"merge", "squash" or "rebase".</param>
    /// <param name="expectedHead">The head commit the user was shown: GitHub refuses when there are newer ones.</param>
    Task MergeAsync(string repositoryPath, int number, string method, string? expectedHead, CancellationToken cancellationToken);

    /// <summary>The pull request's description (empty when it has none).</summary>
    Task<string> GetBodyAsync(string repositoryPath, int number, CancellationToken cancellationToken);

    Task SetBodyAsync(string repositoryPath, int number, string body, CancellationToken cancellationToken);

    /// <summary>
    /// Links the pull requests (bottom first, each based on the one before) as a stack on GitHub, or adds the missing
    /// ones to the stack the bottom ones are already in. Returns what happened, e.g. "linked as stack #59 on GitHub",
    /// or null when GitHub doesn't stack them (nothing to say).
    /// </summary>
    Task<string?> LinkStackAsync(string repositoryPath, IReadOnlyList<int> bottomFirst, CancellationToken cancellationToken);
}

/// <summary>When My Git didn't give the server a way to GitHub.</summary>
internal sealed class NoGitHub : IAgentGitHub
{
    private static AgentToolException Unavailable() => new("My Git can't reach GitHub from here.");

    public Task<IReadOnlyList<AgentPullRequest>> ListPullRequestsAsync(string repositoryPath, CancellationToken cancellationToken) => throw Unavailable();

    public Task<AgentPullRequestDetails> GetPullRequestAsync(string repositoryPath, int number, CancellationToken cancellationToken) => throw Unavailable();

    public Task<AgentPullRequest> CreatePullRequestAsync(
        string repositoryPath, string head, string @base, string title, string body, bool draft, CancellationToken cancellationToken) => throw Unavailable();

    public Task SetBaseAsync(string repositoryPath, int number, string @base, CancellationToken cancellationToken) => throw Unavailable();

    public Task MergeAsync(string repositoryPath, int number, string method, string? expectedHead, CancellationToken cancellationToken) => throw Unavailable();

    public Task<string> GetBodyAsync(string repositoryPath, int number, CancellationToken cancellationToken) => throw Unavailable();

    public Task SetBodyAsync(string repositoryPath, int number, string body, CancellationToken cancellationToken) => throw Unavailable();

    public Task<string?> LinkStackAsync(string repositoryPath, IReadOnlyList<int> bottomFirst, CancellationToken cancellationToken) => throw Unavailable();
}
