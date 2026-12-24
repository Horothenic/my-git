using System.Text.Json;

namespace MyGit.GitHub.PullRequests;

/// <summary>How a check (a GitHub Actions job, or another service's status) stands, or all of a commit's together.</summary>
public enum CheckState
{
    /// <summary>There are no checks.</summary>
    None,
    Pending,
    Passed,
    Failed,

    /// <summary>It didn't run, or has nothing to say (skipped, neutral). Doesn't hold anything back.</summary>
    Skipped,

    /// <summary>It was stopped, usually because a newer run replaced it.</summary>
    Cancelled,
}

/// <summary>One check on a pull request's last commit.</summary>
public sealed record PullRequestCheck(string Name, CheckState State, string? Url);

/// <summary>What someone wrote on a pull request.</summary>
public sealed record PullRequestComment(string Author, string Body, DateTimeOffset? At);

/// <summary>A review: "approved", "changes_requested", "commented" or "dismissed", with its text (often empty).</summary>
public sealed record PullRequestReview(string Author, string State, string Body, DateTimeOffset? At);

/// <summary>A conversation on a line of the changes.</summary>
/// <param name="Line">Null when the line isn't in the changes anymore.</param>
public sealed record PullRequestThread(string Path, int? Line, bool IsResolved, IReadOnlyList<PullRequestComment> Comments);

/// <summary>Everything about one pull request: its description, checks, reviews and comments.</summary>
/// <param name="ReviewDecision">"approved", "changes_requested", "review_required", or null when no review is needed.</param>
/// <param name="Mergeable">"mergeable", "conflicting" or "unknown" (GitHub is still working it out).</param>
public sealed record PullRequestDetails(
    int Number,
    string Title,
    string Url,
    string Head,
    string Base,
    PullRequestState State,
    string Author,
    string Body,
    string? ReviewDecision,
    string Mergeable,
    IReadOnlyList<PullRequestCheck> Checks,
    IReadOnlyList<PullRequestReview> Reviews,
    IReadOnlyList<PullRequestComment> Comments,
    IReadOnlyList<PullRequestThread> Threads)
{
    public CheckState CheckState => Summarize(Checks);

    /// <summary>GitHub's GraphQL query <see cref="Parse"/> reads the answer of.</summary>
    internal const string Query =
        """
        query($owner:String!,$name:String!,$number:Int!){repository(owner:$owner,name:$name){pullRequest(number:$number){
          number title url body state isDraft mergeable reviewDecision headRefName baseRefName author{login}
          commits(last:1){nodes{commit{statusCheckRollup{contexts(first:100){nodes{__typename
            ... on CheckRun{name status conclusion detailsUrl} ... on StatusContext{context state targetUrl}}}}}}}
          reviews(last:30){nodes{author{login} state body submittedAt}}
          comments(last:50){nodes{author{login} body createdAt}}
          reviewThreads(last:50){nodes{isResolved path line comments(first:20){nodes{author{login} body createdAt}}}}
        }}}
        """;

    /// <summary>The checks of the open pull requests, most recently updated first (see <see cref="ParseChecks"/>).</summary>
    internal const string OpenChecksQuery =
        """
        query($owner:String!,$name:String!){repository(owner:$owner,name:$name){
          pullRequests(first:50,states:OPEN,orderBy:{field:UPDATED_AT,direction:DESC}){nodes{number
            commits(last:1){nodes{commit{statusCheckRollup{contexts(first:50){nodes{__typename
              ... on CheckRun{name status conclusion detailsUrl} ... on StatusContext{context state targetUrl}}}}}}}}}
        }}
        """;

    /// <summary>All checks as one: failed if any failed, else pending if any runs, else passed.</summary>
    public static CheckState Summarize(IReadOnlyList<PullRequestCheck> checks) =>
        checks.Count == 0 ? CheckState.None
        : checks.Any(check => check.State == CheckState.Failed) ? CheckState.Failed
        : checks.Any(check => check.State == CheckState.Pending) ? CheckState.Pending
        : checks.Any(check => check.State == CheckState.Cancelled) ? CheckState.Cancelled
        : CheckState.Passed;

    /// <param name="pullRequest">The "pullRequest" object of the answer.</param>
    public static PullRequestDetails Parse(JsonElement pullRequest) => new(
        pullRequest.GetProperty("number").GetInt32(),
        Text(pullRequest, "title"),
        Text(pullRequest, "url"),
        Text(pullRequest, "headRefName"),
        Text(pullRequest, "baseRefName"),
        Text(pullRequest, "state") switch
        {
            "MERGED" => PullRequestState.Merged,
            "CLOSED" => PullRequestState.Closed,
            _ => pullRequest.GetProperty("isDraft").GetBoolean() ? PullRequestState.Draft : PullRequestState.Open,
        },
        AuthorOf(pullRequest),
        Text(pullRequest, "body"),
        Text(pullRequest, "reviewDecision") is { Length: > 0 } decision ? decision.ToLowerInvariant() : null,
        Text(pullRequest, "mergeable").ToLowerInvariant(),
        ParseChecks(pullRequest),
        [.. Nodes(pullRequest, "reviews").Select(review => new PullRequestReview(
            AuthorOf(review), Text(review, "state").ToLowerInvariant(), Text(review, "body"), When(review, "submittedAt")))],
        [.. Nodes(pullRequest, "comments").Select(ParseComment)],
        [.. Nodes(pullRequest, "reviewThreads").Select(thread => new PullRequestThread(
            Text(thread, "path"),
            thread.GetProperty("line") is { ValueKind: JsonValueKind.Number } line ? line.GetInt32() : null,
            thread.GetProperty("isResolved").GetBoolean(),
            [.. Nodes(thread, "comments").Select(ParseComment)]))]);

    /// <summary>
    /// The checks of a pull request's last commit, one per name. A push to a branch with a pull request can run the
    /// same workflow twice, with one of the runs cancelled: a cancelled one only counts when nothing else has its name.
    /// </summary>
    public static IReadOnlyList<PullRequestCheck> ParseChecks(JsonElement pullRequest)
    {
        if (Nodes(pullRequest, "commits").FirstOrDefault() is not { ValueKind: JsonValueKind.Object } node
            || node.GetProperty("commit").GetProperty("statusCheckRollup") is not { ValueKind: JsonValueKind.Object } rollup)
        {
            return [];
        }

        return Nodes(rollup, "contexts")
            .Select(ParseCheck)
            .GroupBy(check => check.Name, StringComparer.Ordinal)
            .Select(group => group.OrderBy(check => check.State switch
            {
                CheckState.Failed => 0,
                CheckState.Pending => 1,
                CheckState.Passed => 2,
                CheckState.Skipped => 3,
                _ => 4,
            }).First())
            .ToList();
    }

    private static PullRequestCheck ParseCheck(JsonElement check)
    {
        if (Text(check, "__typename") == "StatusContext")
        {
            return new PullRequestCheck(Text(check, "context"), Text(check, "state") switch
            {
                "SUCCESS" => CheckState.Passed,
                "PENDING" or "EXPECTED" => CheckState.Pending,
                _ => CheckState.Failed,
            }, Link(check, "targetUrl"));
        }

        var state = Text(check, "status") != "COMPLETED"
            ? CheckState.Pending
            : Text(check, "conclusion") switch
            {
                "SUCCESS" => CheckState.Passed,
                "SKIPPED" or "NEUTRAL" => CheckState.Skipped,
                "CANCELLED" or "STALE" => CheckState.Cancelled,
                _ => CheckState.Failed,
            };
        return new PullRequestCheck(Text(check, "name"), state, Link(check, "detailsUrl"));
    }

    private static PullRequestComment ParseComment(JsonElement comment) =>
        new(AuthorOf(comment), Text(comment, "body"), When(comment, "createdAt"));

    // A deleted account has no author; GitHub shows those as "ghost".
    private static string AuthorOf(JsonElement item) =>
        item.GetProperty("author") is { ValueKind: JsonValueKind.Object } author ? Text(author, "login") : "ghost";

    private static IEnumerable<JsonElement> Nodes(JsonElement item, string property) =>
        item.GetProperty(property) is { ValueKind: JsonValueKind.Object } list
            ? list.GetProperty("nodes").EnumerateArray().Where(node => node.ValueKind == JsonValueKind.Object)
            : [];

    private static string Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    private static string? Link(JsonElement item, string property) => Text(item, property) is { Length: > 0 } link ? link : null;

    private static DateTimeOffset? When(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;
}
