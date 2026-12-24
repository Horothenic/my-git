using System.Text.Json;
using MyGit.GitHub.PullRequests;

namespace MyGit.Core.Tests.PullRequests;

public sealed class PullRequestDetailsTests
{
    // As GitHub answers PullRequestDetails' query.
    private static PullRequestDetails Parse(string checks, string state = "OPEN", string isDraft = "false") => PullRequestDetails.Parse(JsonDocument.Parse(
        $$"""
        {
          "number": 85, "title": "Fix login", "url": "https://github.com/o/r/pull/85", "body": "Why", "state": "{{state}}", "isDraft": {{isDraft}},
          "mergeable": "CONFLICTING", "reviewDecision": "CHANGES_REQUESTED", "headRefName": "fix", "baseRefName": "main", "author": null,
          "commits": { "nodes": [ { "commit": { "statusCheckRollup": {{checks}} } } ] },
          "reviews": { "nodes": [ { "author": { "login": "ana" }, "state": "CHANGES_REQUESTED", "body": "Please test it", "submittedAt": "2026-12-01T10:00:00Z" } ] },
          "comments": { "nodes": [] },
          "reviewThreads": { "nodes": [ { "isResolved": false, "path": "a.cs", "line": null,
            "comments": { "nodes": [ { "author": { "login": "ana" }, "body": "Why this?", "createdAt": "2026-12-01T10:00:00Z" } ] } } ] }
        }
        """).RootElement);

    private static string Run(string name, string status, string? conclusion) =>
        $$"""{ "__typename": "CheckRun", "name": "{{name}}", "status": "{{status}}", "conclusion": {{(conclusion is null ? "null" : $"\"{conclusion}\"")}}, "detailsUrl": "https://github.com/run" }""";

    private static string Checks(params string[] checks) => $$"""{ "contexts": { "nodes": [ {{string.Join(", ", checks)}} ] } }""";

    [Fact]
    public void Reads_the_description_reviews_and_conversations()
    {
        var details = Parse("null");

        Assert.Equal((85, "fix", "main", "ghost"), (details.Number, details.Head, details.Base, details.Author));
        Assert.Equal((PullRequestState.Open, "conflicting", "changes_requested"), (details.State, details.Mergeable, details.ReviewDecision));
        Assert.Equal(("ana", "Please test it"), (details.Reviews[0].Author, details.Reviews[0].Body));
        Assert.Equal(("a.cs", (int?)null, false), (details.Threads[0].Path, details.Threads[0].Line, details.Threads[0].IsResolved));
        Assert.Equal(CheckState.None, details.CheckState);
    }

    [Theory]
    [InlineData("OPEN", "true", PullRequestState.Draft)]
    [InlineData("MERGED", "false", PullRequestState.Merged)]
    [InlineData("CLOSED", "true", PullRequestState.Closed)]
    public void Reads_the_state(string state, string isDraft, PullRequestState expected) =>
        Assert.Equal(expected, Parse("null", state, isDraft).State);

    [Fact]
    public void A_cancelled_run_doesnt_count_when_another_with_its_name_finished()
    {
        var details = Parse(Checks(Run("mac", "COMPLETED", "CANCELLED"), Run("mac", "COMPLETED", "SUCCESS"), Run("windows", "COMPLETED", "SUCCESS")));

        Assert.Equal(["mac", "windows"], details.Checks.Select(check => check.Name));
        Assert.Equal(CheckState.Passed, details.CheckState);
    }

    [Fact]
    public void Checks_are_said_in_words_only_when_there_are_any()
    {
        var info = new PullRequestInfo(1, "Fix", PullRequestState.Open, "https://github.com/o/r/pull/1", "fix", "main", DateTimeOffset.Now);

        Assert.Equal(string.Empty, info.ChecksText);
        Assert.Equal("checks failed", (info with { Checks = CheckState.Failed }).ChecksText);
    }

    [Fact]
    public void One_failure_is_enough_and_a_running_check_keeps_it_pending()
    {
        Assert.Equal(CheckState.Failed, Parse(Checks(Run("mac", "IN_PROGRESS", null), Run("windows", "COMPLETED", "TIMED_OUT"))).CheckState);
        Assert.Equal(CheckState.Pending, Parse(Checks(Run("mac", "QUEUED", null), Run("windows", "COMPLETED", "SUCCESS"))).CheckState);
        Assert.Equal(CheckState.Passed, Parse(Checks(
            Run("mac", "COMPLETED", "SKIPPED"),
            """{ "__typename": "StatusContext", "context": "deploy", "state": "SUCCESS", "targetUrl": null }""")).CheckState);
    }
}
