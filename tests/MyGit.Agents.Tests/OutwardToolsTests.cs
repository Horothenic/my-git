using ModelContextProtocol.Client;
using MyGit.Core.Operations;
using MyGit.Core.Stacks;
using MyGit.Core.Tests;
using static MyGit.Agents.Tests.AgentServerFixture;

namespace MyGit.Agents.Tests;

/// <summary>Answers the approval card as a test says: allow, deny, or never (until the time is up).</summary>
internal sealed class FakeApprover(bool? answer)
{
    public List<ApprovalRequest> Asked { get; } = [];

    public bool? Answer { get; } = answer;

    public bool WasCancelled { get; private set; }

    /// <summary>What happens while the card is up, before the answer.</summary>
    public Func<Task>? WhileAsking { get; set; }

    public IAgentApprover Approver => new Adapter(this);

    private sealed class Adapter(FakeApprover owner) : IAgentApprover
    {
        public async Task<bool> AskAsync(ApprovalRequest request, CancellationToken cancellationToken)
        {
            owner.Asked.Add(request);
            if (owner.WhileAsking is { } happens)
            {
                await happens();
            }

            if (owner.Answer is { } given)
            {
                return given;
            }

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return true;
            }
            catch (OperationCanceledException)
            {
                owner.WasCancelled = true;
                throw;
            }
        }
    }
}

/// <summary>GitHub's pull requests, in memory: what agents created, retargeted and merged.</summary>
internal sealed class FakeGitHub : IAgentGitHub
{
    public List<AgentPullRequest> PullRequests { get; } = [];

    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<AgentPullRequest>> ListPullRequestsAsync(string repositoryPath, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgentPullRequest>>([.. PullRequests]);

    public Task<AgentPullRequestDetails> GetPullRequestAsync(string repositoryPath, int number, CancellationToken cancellationToken)
    {
        var found = PullRequests.SingleOrDefault(pullRequest => pullRequest.Number == number) ?? throw new AgentToolException($"There's no #{number}.");
        return Task.FromResult(new AgentPullRequestDetails(
            number, found.Title, found.Url, found.Head, found.Base, found.State, "ana", Bodies.GetValueOrDefault(number, string.Empty), null, "mergeable",
            "failed", [new AgentCheck("windows", "failed", null)], [], [new AgentComment("ben", "Looks good", null)], []));
    }

    public Task<AgentPullRequest> CreatePullRequestAsync(string repositoryPath, string head, string @base, string title, string body, bool draft, CancellationToken cancellationToken)
    {
        var created = new AgentPullRequest(PullRequests.Count + 1, title, $"https://github.com/o/r/pull/{PullRequests.Count + 1}", head, @base, draft ? "draft" : "open");
        PullRequests.Add(created);
        Calls.Add($"create {head}->{@base}{(draft ? " draft" : string.Empty)}");
        return Task.FromResult(created);
    }

    public Task SetBaseAsync(string repositoryPath, int number, string @base, CancellationToken cancellationToken)
    {
        Replace(number, pullRequest => pullRequest with { Base = @base });
        Calls.Add($"base #{number}->{@base}");
        return Task.CompletedTask;
    }

    /// <summary>The head commit each merge was pinned to.</summary>
    public List<string?> MergedHeads { get; } = [];

    public Task MergeAsync(string repositoryPath, int number, string method, string? expectedHead, CancellationToken cancellationToken)
    {
        MergedHeads.Add(expectedHead);
        if (PullRequests.Single(pullRequest => pullRequest.Number == number).Title.Contains("conflict", StringComparison.Ordinal))
        {
            throw new AgentToolException("Merge conflict.");
        }

        Replace(number, pullRequest => pullRequest with { State = "merged" });
        Calls.Add($"merge #{number} {method}");
        return Task.CompletedTask;
    }

    public Dictionary<int, string> Bodies { get; } = [];

    public List<IReadOnlyList<int>> Linked { get; } = [];

    public Task<string> GetBodyAsync(string repositoryPath, int number, CancellationToken cancellationToken) =>
        Task.FromResult(Bodies.GetValueOrDefault(number, string.Empty));

    public Task SetBodyAsync(string repositoryPath, int number, string body, CancellationToken cancellationToken)
    {
        Bodies[number] = body;
        Calls.Add($"body #{number}");
        return Task.CompletedTask;
    }

    public Task<string?> LinkStackAsync(string repositoryPath, IReadOnlyList<int> bottomFirst, CancellationToken cancellationToken)
    {
        Linked.Add([.. bottomFirst]);
        return Task.FromResult<string?>("linked as stack #99 on GitHub");
    }

    private void Replace(int number, Func<AgentPullRequest, AgentPullRequest> change)
    {
        var index = PullRequests.FindIndex(pullRequest => pullRequest.Number == number);
        PullRequests[index] = change(PullRequests[index]);
    }
}

/// <summary>
/// The tools that reach GitHub (a bare repository stands in for it) and the approval card in front of the critical ones.
/// </summary>
public sealed class OutwardToolsTests : IAsyncLifetime
{
    private readonly string _remote = TempRepository.CreateEmptyFolder();
    private readonly FakeGitHub _gitHub = new();
    private AgentServerFixture _fixture = null!;
    private McpClient _client = null!;
    private FakeApprover _approver = new(answer: true);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_fixture is not null)
        {
            await _fixture.DisposeAsync();
        }

        TempRepository.DeleteFolder(_remote);
    }

    // A repository with one commit on main, pushed to "GitHub", and an agent at this level whose card answers so.
    private async Task StartAsync(bool? answer = true, AgentLevel level = AgentLevel.Outward, TimeSpan? timeout = null)
    {
        _approver = new FakeApprover(answer);
        _fixture = await AgentServerFixture.StartAsync(level, _approver.Approver, _gitHub, timeout);
        await _fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await _fixture.Repository.Git.RunCheckedAsync(_remote, ["init", "--bare", "-q", "-b", "main"]);
        await _fixture.Repository.RunAsync("remote", "add", "origin", _remote);
        await _fixture.Repository.RunAsync("push", "-q", "-u", "origin", "main");
        _client = await _fixture.ConnectAsync();
    }

    private Dictionary<string, object?> On(params (string Key, object? Value)[] arguments)
    {
        var all = new Dictionary<string, object?> { ["repository"] = _fixture.RepositoryName };
        foreach (var (key, value) in arguments)
        {
            all[key] = value;
        }

        return all;
    }

    private async Task<string> OkAsync(string tool, params (string Key, object? Value)[] arguments)
    {
        var result = await CallAsync(_client, tool, On(arguments));
        Assert.True(result.IsError is not true, $"{tool}: {Text(result)}");
        return Text(result);
    }

    private async Task<string> RefusedAsync(string tool, params (string Key, object? Value)[] arguments)
    {
        var result = await CallAsync(_client, tool, On(arguments));
        Assert.True(result.IsError, $"{tool} should have been refused: {Text(result)}");
        return Text(result);
    }

    private async Task<string> GitAsync(params string[] arguments) => (await _fixture.Repository.RunAsync(arguments)).StandardOutput.Trim();

    private async Task<string> OnGitHubAsync(string branch)
    {
        var result = await _fixture.Repository.Git.RunAsync(_remote, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"]);
        return result.Succeeded ? result.StandardOutput.Trim() : "(none)";
    }

    private async Task NewBranchAsync(string name, string file)
    {
        await _fixture.Repository.RunAsync("switch", "-q", "-c", name);
        await _fixture.Repository.CommitFileAsync(file, $"{name}\n", $"Work on {name}");
    }

    [Fact]
    public async Task An_agent_without_Everything_is_refused_before_anything_is_asked_or_pushed()
    {
        await StartAsync(level: AgentLevel.Local);
        await NewBranchAsync("fix", "f.txt");

        var message = await RefusedAsync("push");

        Assert.Contains("can only read and make local changes", message);
        Assert.Empty(_approver.Asked);
        Assert.Equal("(none)", await OnGitHubAsync("fix"));
        Assert.Equal(("push", false), (_fixture.Activity.Entries[0].Tool, _fixture.Activity.Entries[0].Succeeded));
    }

    [Fact]
    public async Task Pushing_your_branch_just_happens_and_publishes_it()
    {
        await StartAsync(answer: false); // would deny: it isn't asked
        await NewBranchAsync("fix", "f.txt");

        Assert.Equal("Published fix to origin/fix (1 commit).", await OkAsync("push"));
        Assert.Equal(await GitAsync("rev-parse", "fix"), await OnGitHubAsync("fix"));
        Assert.Empty(_approver.Asked);

        await _fixture.Repository.CommitFileAsync("g.txt", "g\n", "More");
        Assert.Equal("Pushed 1 commit to origin/fix.", await OkAsync("push"));
        Assert.Contains("nothing to push", await RefusedAsync("push"));
        Assert.Empty(_approver.Asked);
    }

    [Fact]
    public async Task Pushing_to_main_asks_and_a_denial_pushes_nothing()
    {
        await StartAsync(answer: false);
        var before = await OnGitHubAsync("main");
        await _fixture.Repository.CommitFileAsync("b.txt", "b\n", "Straight to main");

        var message = await RefusedAsync("push");

        Assert.Contains("denied", message);
        Assert.Equal(before, await OnGitHubAsync("main"));
        var asked = Assert.Single(_approver.Asked);
        Assert.Equal((ApprovalKind.PushToDefault, "push to main", "Push to main"), (asked.Kind, asked.Action, asked.ConfirmLabel));
        Assert.Matches("^\\+ [0-9a-f]{7} Straight to main$", Assert.Single(asked.Lines));
        Assert.Contains("without a pull request", asked.Warning);
        Assert.Equal("test agent", asked.Agent.Name);
    }

    [Fact]
    public async Task Pushing_to_main_goes_up_when_allowed()
    {
        await StartAsync(answer: true);
        await _fixture.Repository.CommitFileAsync("b.txt", "b\n", "Straight to main");

        Assert.Equal("Pushed 1 commit to origin/main.", await OkAsync("push"));
        Assert.Equal(await GitAsync("rev-parse", "main"), await OnGitHubAsync("main"));
    }

    [Fact]
    public async Task A_branch_with_another_name_that_tracks_main_asks_too()
    {
        await StartAsync(answer: false);
        var before = await OnGitHubAsync("main");
        await _fixture.Repository.RunAsync("config", "push.default", "upstream");
        await _fixture.Repository.RunAsync("switch", "-q", "-c", "fix", "--track", "origin/main");
        await _fixture.Repository.CommitFileAsync("b.txt", "b\n", "Straight to main");

        Assert.Contains("denied", await RefusedAsync("push"));

        Assert.Equal((ApprovalKind.PushToDefault, "push to main"), (_approver.Asked[0].Kind, _approver.Asked[0].Action));
        Assert.Equal(before, await OnGitHubAsync("main"));
    }

    [Fact]
    public async Task A_commit_made_while_the_card_was_up_isnt_pushed()
    {
        await StartAsync(answer: true);
        var before = await OnGitHubAsync("main");
        await _fixture.Repository.CommitFileAsync("b.txt", "b\n", "On the card");
        _approver.WhileAsking = () => _fixture.Repository.CommitFileAsync("c.txt", "c\n", "Not on the card");

        Assert.Contains("changed while the user was being asked", await RefusedAsync("push"));

        Assert.Equal(before, await OnGitHubAsync("main"));
    }

    [Fact]
    public async Task A_merge_is_pinned_to_the_commit_on_the_card()
    {
        await StartAsync(answer: true);
        _gitHub.PullRequests.Add(new AgentPullRequest(7, "Fix login", "u", "fix", "main", "open", "abc123"));

        await OkAsync("merge_pull_request", ("number", 7));

        Assert.Equal(["abc123"], _gitHub.MergedHeads);
    }

    [Fact]
    public async Task A_force_push_shows_what_it_replaces_and_needs_the_OK()
    {
        await StartAsync(answer: true);
        await NewBranchAsync("fix", "f.txt");
        await OkAsync("push");
        await File.WriteAllTextAsync(Path.Combine(_fixture.Repository.Path, "f.txt"), "better\n");
        await _fixture.Repository.RunAsync("commit", "-q", "-a", "--amend", "-m", "Work on fix, better");

        Assert.Contains("force=true", await RefusedAsync("push"));
        Assert.Empty(_approver.Asked);

        Assert.Equal("Force pushed fix to origin/fix: 1 up, 1 replaced.", await OkAsync("push", ("force", true)));

        var asked = Assert.Single(_approver.Asked);
        Assert.Equal((ApprovalKind.ForcePush, "Force push", true), (asked.Kind, asked.ConfirmLabel, asked.IsDanger));
        Assert.Collection(asked.Lines,
            line => Assert.EndsWith("Work on fix, better", line),
            line => Assert.Matches("^− [0-9a-f]{7} Work on fix$", line));
        Assert.Contains("Replaces 1 commit on GitHub", asked.Warning);
        Assert.Equal(await GitAsync("rev-parse", "fix"), await OnGitHubAsync("fix"));
    }

    [Fact]
    public async Task Force_with_nothing_to_replace_is_a_plain_push_without_asking()
    {
        await StartAsync(answer: false);
        await NewBranchAsync("fix", "f.txt");

        Assert.StartsWith("Published fix", await OkAsync("push", ("force", true)));
        Assert.Empty(_approver.Asked);
    }

    [Fact]
    public async Task Nobody_answering_in_time_refuses_it_and_takes_the_card_away()
    {
        await StartAsync(answer: null, timeout: TimeSpan.FromMilliseconds(300));
        var before = await OnGitHubAsync("main");
        await _fixture.Repository.CommitFileAsync("b.txt", "b\n", "Straight to main");

        var message = await RefusedAsync("push");

        Assert.Contains("Nobody answered in My Git", message);
        Assert.True(_approver.WasCancelled);
        Assert.Equal(before, await OnGitHubAsync("main"));
        Assert.Contains("Nobody answered", _fixture.Activity.Entries[0].Error);
    }

    [Fact]
    public async Task Pushing_a_stack_lists_each_branch_on_one_card()
    {
        await StartAsync(answer: true);
        await NewBranchAsync("one", "1.txt");
        await OkAsync("push");
        await NewBranchAsync("two", "2.txt");
        await new StackService(_fixture.Repository.Git, new RebaseService(_fixture.Repository.Git)).CreateStackAsync(_fixture.Repository.Path, "main", ["one", "two"]);
        await _fixture.Repository.RunAsync("switch", "-q", "one");
        await _fixture.Repository.CommitFileAsync("1b.txt", "1b\n", "More on one");

        Assert.Equal("Pushed the stack one (2 branches).", await OkAsync("push_stack"));

        var asked = Assert.Single(_approver.Asked);
        Assert.Equal((ApprovalKind.PushStack, "push the stack one", "Push 2 branches"), (asked.Kind, asked.Action, asked.ConfirmLabel));
        Assert.Equal(["one: 1 up", "two: new on GitHub (1 commit)"], asked.Lines);
        Assert.Null(asked.Warning);
        Assert.Equal(await GitAsync("rev-parse", "one"), await OnGitHubAsync("one"));
        Assert.Equal(await GitAsync("rev-parse", "two"), await OnGitHubAsync("two"));

        Assert.Contains("already on GitHub", await RefusedAsync("push_stack", ("branch", "two")));
        Assert.Contains("isn't in a stack", await RefusedAsync("push_stack", ("branch", "main")));
    }

    [Fact]
    public async Task Opening_a_pull_request_needs_the_branch_pushed_and_doesnt_ask()
    {
        await StartAsync(answer: false);
        await NewBranchAsync("one", "1.txt");
        Assert.Contains("isn't on GitHub yet", await RefusedAsync("create_pull_request", ("title", "One")));

        await OkAsync("push");
        await NewBranchAsync("two", "2.txt");
        await OkAsync("push");
        await new StackService(_fixture.Repository.Git, new RebaseService(_fixture.Repository.Git)).CreateStackAsync(_fixture.Repository.Path, "main", ["one", "two"]);

        Assert.Equal("Opened draft pull request #1 “Two”, two → one: https://github.com/o/r/pull/1.",
            await OkAsync("create_pull_request", ("title", "Two"), ("draft", true)));
        Assert.Equal("Opened pull request #2 “One”, one → main: https://github.com/o/r/pull/2.",
            await OkAsync("create_pull_request", ("title", "One"), ("branch", "one")));
        Assert.Equal(["create two->one draft", "create one->main"], _gitHub.Calls);
        Assert.Empty(_approver.Asked);

        await _fixture.Repository.CommitFileAsync("2b.txt", "2b\n", "Not pushed");
        Assert.Contains("1 commit of two isn't on GitHub yet", await RefusedAsync("create_pull_request", ("title", "Again")));
    }

    [Fact]
    public async Task Merging_a_pull_request_asks_and_a_denial_merges_nothing()
    {
        await StartAsync(answer: false);
        _gitHub.PullRequests.Add(new AgentPullRequest(7, "Fix login", "u", "fix", "main", "open"));

        Assert.Contains("denied", await RefusedAsync("merge_pull_request", ("number", 7), ("method", "squash")));

        Assert.Empty(_gitHub.Calls);
        var asked = Assert.Single(_approver.Asked);
        Assert.Equal((ApprovalKind.Merge, "merge pull request #7", "Merge"), (asked.Kind, asked.Action, asked.ConfirmLabel));
        Assert.Contains("fix → main · squash", asked.Where);
        Assert.Equal(["#7 Fix login"], asked.Lines);
    }

    [Fact]
    public async Task Merging_checks_the_pull_request_and_the_method_before_asking()
    {
        await StartAsync(answer: true);
        _gitHub.PullRequests.Add(new AgentPullRequest(7, "Fix login", "u", "fix", "main", "open"));
        _gitHub.PullRequests.Add(new AgentPullRequest(8, "Half done", "u", "half", "main", "draft"));

        Assert.Contains("no pull request #9", await RefusedAsync("merge_pull_request", ("number", 9)));
        Assert.Contains("is a draft", await RefusedAsync("merge_pull_request", ("number", 8)));
        Assert.Contains("isn't a merge method", await RefusedAsync("merge_pull_request", ("number", 7), ("method", "octopus")));
        Assert.Empty(_approver.Asked);

        Assert.Equal("Merged #7 “Fix login” into main (merge).", await OkAsync("merge_pull_request", ("number", 7)));
        Assert.Equal(["merge #7 merge"], _gitHub.Calls);
        Assert.Contains("is merged", await RefusedAsync("merge_pull_request", ("number", 7)));
    }

    [Fact]
    public async Task Merging_a_stack_is_one_card_bottom_first_each_pointed_at_main()
    {
        await StartAsync(answer: true);
        await NewBranchAsync("one", "1.txt");
        await NewBranchAsync("two", "2.txt");
        await new StackService(_fixture.Repository.Git, new RebaseService(_fixture.Repository.Git)).CreateStackAsync(_fixture.Repository.Path, "main", ["one", "two"]);
        _gitHub.PullRequests.Add(new AgentPullRequest(11, "Two", "u", "two", "one", "open"));
        _gitHub.PullRequests.Add(new AgentPullRequest(10, "One", "u", "one", "main", "open"));

        Assert.Equal("Merged the stack one into main: #10, #11 (squash).", await OkAsync("merge_stack", ("method", "squash")));

        Assert.Equal(["merge #10 squash", "base #11->main", "merge #11 squash"], _gitHub.Calls);
        var asked = Assert.Single(_approver.Asked);
        Assert.Equal(("merge the stack one", "Merge 2 pull requests"), (asked.Action, asked.ConfirmLabel));
        Assert.Equal(["#10 One (one)", "#11 Two (two)"], asked.Lines);
    }

    [Fact]
    public async Task Merging_a_stack_refuses_a_branch_without_a_pull_request_and_says_what_merged_before_a_failure()
    {
        await StartAsync(answer: true);
        await NewBranchAsync("one", "1.txt");
        await NewBranchAsync("two", "2.txt");
        await new StackService(_fixture.Repository.Git, new RebaseService(_fixture.Repository.Git)).CreateStackAsync(_fixture.Repository.Path, "main", ["one", "two"]);
        _gitHub.PullRequests.Add(new AgentPullRequest(10, "One", "u", "one", "main", "open"));

        Assert.Contains("two has no open pull request", await RefusedAsync("merge_stack"));
        Assert.Empty(_approver.Asked);

        _gitHub.PullRequests.Add(new AgentPullRequest(11, "Two, with a conflict", "u", "two", "main", "open"));
        var message = await RefusedAsync("merge_stack");
        Assert.Contains("Merged #10, then #11 failed", message);
        Assert.Contains("Merge conflict.", message);
    }

    [Fact]
    public async Task Deleting_a_GitHub_branch_asks_and_Undo_puts_it_back()
    {
        await StartAsync(answer: true);
        await NewBranchAsync("old", "o.txt");
        await OkAsync("push");
        var tip = await OnGitHubAsync("old");

        Assert.Equal("Deleted origin/old on GitHub.", await OkAsync("delete_github_branch", ("branch", "origin/old")));

        Assert.Equal("(none)", await OnGitHubAsync("old"));
        Assert.Equal("old", await GitAsync("branch", "--show-current")); // the local branch stays
        var asked = Assert.Single(_approver.Asked);
        Assert.Equal((ApprovalKind.DeleteOnGitHub, "Delete on GitHub", true), (asked.Kind, asked.ConfirmLabel, asked.IsDanger));
        Assert.Equal("1 commit on it isn't in main.", asked.Lines[^1]);

        Assert.Null(await _fixture.Activity.Entries[0].UndoAsync());
        Assert.Equal(tip, await OnGitHubAsync("old"));
    }

    [Fact]
    public async Task The_default_branch_is_never_deleted_and_isnt_even_asked()
    {
        await StartAsync(answer: true);
        await _fixture.Repository.RunAsync("fetch", "-q", "origin");

        Assert.Contains("default branch", await RefusedAsync("delete_github_branch", ("branch", "main")));
        Assert.Contains("There's no origin/nope", await RefusedAsync("delete_github_branch", ("branch", "nope")));
        Assert.Empty(_approver.Asked);
        Assert.NotEqual("(none)", await OnGitHubAsync("main"));
    }

    [Fact]
    public async Task Fetch_and_pull_bring_GitHubs_commits_here()
    {
        await StartAsync(answer: false, level: AgentLevel.Local);
        var other = TempRepository.CreateEmptyFolder();
        try
        {
            var git = _fixture.Repository.Git;
            await git.RunCheckedAsync(Path.GetDirectoryName(other)!, ["clone", "-q", _remote, other]);
            await git.RunCheckedAsync(other, ["-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "From elsewhere"]);
            await git.RunCheckedAsync(other, ["push", "-q", "origin", "main"]);

            Assert.Equal("Fetched from GitHub.", await OkAsync("fetch"));
            Assert.Equal("Pulled 1 commit from origin/main.", await OkAsync("pull"));
            Assert.Equal("From elsewhere", await GitAsync("log", "-1", "--format=%s"));
            Assert.Equal("Already up to date with origin/main.", await OkAsync("pull", ("mode", "ff-only")));
            Assert.Contains("isn't a pull mode", await RefusedAsync("pull", ("mode", "sideways")));
        }
        finally
        {
            TempRepository.DeleteFolder(other);
        }
    }

    [Fact]
    public async Task List_pull_requests_gives_the_open_ones_unless_asked_for_all()
    {
        await StartAsync(level: AgentLevel.Read);
        _gitHub.PullRequests.Add(new AgentPullRequest(1, "Open", "u", "a", "main", "open"));
        _gitHub.PullRequests.Add(new AgentPullRequest(2, "Merged", "u", "b", "main", "merged"));

        var open = Json(await CallAsync(_client, "list_pull_requests", On()));
        var all = Json(await CallAsync(_client, "list_pull_requests", On(("open_only", false))));

        Assert.Equal([1], open.EnumerateArray().Select(item => item.GetProperty("number").GetInt32()));
        Assert.Equal(2, all.GetArrayLength());
    }

    [Fact]
    public async Task Get_pull_request_finds_it_by_number_or_by_branch()
    {
        await StartAsync(level: AgentLevel.Read);
        _gitHub.PullRequests.Add(new AgentPullRequest(6, "First try", "https://github.com/o/r/pull/6", "fix", "main", "closed"));
        _gitHub.PullRequests.Add(new AgentPullRequest(7, "Fix login", "https://github.com/o/r/pull/7", "fix", "main", "open"));

        Assert.Contains("\"checkState\":\"failed\"", await OkAsync("get_pull_request", ("number", 6)));
        Assert.Contains("Fix login", await OkAsync("get_pull_request", ("branch", "fix"))); // the open one
        Assert.Contains("main has no pull request", await RefusedAsync("get_pull_request")); // the current branch
        Assert.Contains("no #9", await RefusedAsync("get_pull_request", ("number", 9)));
    }

    [Fact]
    public async Task Without_a_way_to_ask_the_critical_ones_are_refused()
    {
        _fixture = await AgentServerFixture.StartAsync(AgentLevel.Outward);
        await _fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await _fixture.Repository.Git.RunCheckedAsync(_remote, ["init", "--bare", "-q", "-b", "main"]);
        await _fixture.Repository.RunAsync("remote", "add", "origin", _remote);
        await _fixture.Repository.RunAsync("push", "-q", "-u", "origin", "main");
        _client = await _fixture.ConnectAsync();
        await _fixture.Repository.CommitFileAsync("b.txt", "b\n", "Straight to main");

        Assert.Contains("can't ask right now", await RefusedAsync("push"));
        Assert.Contains("can't reach GitHub", await RefusedAsync("list_pull_requests"));
    }
}
