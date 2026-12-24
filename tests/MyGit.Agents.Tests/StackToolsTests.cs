using System.Text.Json;
using ModelContextProtocol.Client;
using MyGit.Core.Tests;
using static MyGit.Agents.Tests.AgentServerFixture;

namespace MyGit.Agents.Tests;

/// <summary>The Stacks tab, for agents: making and changing stacks (with Undo), their pull requests, and syncing after a merge.</summary>
public sealed class StackToolsTests : IAsyncLifetime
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

    // One commit on main, pushed to "GitHub".
    private async Task StartAsync(bool? answer = true, AgentLevel level = AgentLevel.Outward)
    {
        _approver = new FakeApprover(answer);
        _fixture = await AgentServerFixture.StartAsync(level, _approver.Approver, _gitHub);
        await _fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await _fixture.Repository.Git.RunCheckedAsync(_remote, ["init", "--bare", "-q", "-b", "main"]);
        await _fixture.Repository.RunAsync("remote", "add", "origin", _remote);
        await _fixture.Repository.RunAsync("push", "-q", "-u", "origin", "main");
        _client = await _fixture.ConnectAsync();
    }

    private Dictionary<string, object?> On((string Key, object? Value)[] arguments)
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

    private async Task<bool> ExistsAsync(string branch) =>
        (await _fixture.Repository.Git.RunAsync(_fixture.Repository.Path, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"])).Succeeded;

    private async Task<string> OnGitHubAsync(string branch)
    {
        var result = await _fixture.Repository.Git.RunAsync(_remote, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"]);
        return result.Succeeded ? result.StandardOutput.Trim() : "(none)";
    }

    // A branch with one commit, made from wherever you are.
    private async Task NewBranchAsync(string name, string from = "main")
    {
        await _fixture.Repository.RunAsync("switch", "-q", "-c", name, from);
        await _fixture.Repository.CommitFileAsync($"{name}.txt", $"{name}\n", $"Work on {name}");
    }

    // The stacks as list_stacks shows them: each one's branches as (name, parent, needs restack).
    private async Task<List<List<(string? Name, string? Parent, bool NeedsRestack)>>> StacksAsync()
    {
        var stacks = Json(await CallAsync(_client, "list_stacks", On([])));
        return [.. stacks.EnumerateArray().Select(stack => stack.GetProperty("branches").EnumerateArray()
            .Select(branch => (branch.GetProperty("name").GetString(), branch.GetProperty("parent").GetString(), branch.GetProperty("needsRestack").GetBoolean()))
            .ToList())];
    }

    private async Task UndoLastAsync()
    {
        var entry = _fixture.Activity.Entries.First(entry => entry.Succeeded); // refusals are listed too
        Assert.True(entry.CanUndo, $"{entry.Tool} can't be undone");
        Assert.Null(await entry.UndoAsync());
    }

    [Fact]
    public async Task Create_stack_stacks_the_branches_given_and_undo_takes_the_stack_apart()
    {
        await StartAsync();
        await NewBranchAsync("a");
        await NewBranchAsync("b", from: "a");

        Assert.Equal("Made a stack on main: a → b.", await OkAsync("create_stack", ("branches", new[] { "a", "b" })));
        Assert.Equal([("a", "main", false), ("b", "a", false)], Assert.Single(await StacksAsync()));

        await UndoLastAsync();
        Assert.Empty(await StacksAsync());
        Assert.True(await ExistsAsync("b"));
    }

    [Fact]
    public async Task Create_stack_from_the_top_takes_the_branches_below_it_and_refuses_main_or_a_stacked_branch()
    {
        await StartAsync();
        await NewBranchAsync("a");
        await NewBranchAsync("b", from: "a");

        Assert.Contains("can't be in one", await RefusedAsync("create_stack", ("branches", new[] { "main", "a" })));
        Assert.Contains("no local branch \"nope\"", await RefusedAsync("create_stack", ("branches", new[] { "nope" })));

        await OkAsync("create_stack", ("top", "b"));
        Assert.Equal([("a", "main", false), ("b", "a", false)], Assert.Single(await StacksAsync()));
        Assert.Contains("already in the stack", await RefusedAsync("create_stack", ("branches", new[] { "b" })));
    }

    [Fact]
    public async Task Stack_branch_on_top_creates_and_switches_and_undo_goes_back_and_deletes_it()
    {
        await StartAsync(level: AgentLevel.Local);

        Assert.Equal("Created first on top of main and switched to it.", await OkAsync("stack_branch_on_top", ("name", "first")));
        await _fixture.Repository.CommitFileAsync("f.txt", "f\n", "First work");
        Assert.Equal("Created second on top of first and switched to it.", await OkAsync("stack_branch_on_top", ("name", "second")));
        Assert.Equal("second", await GitAsync("branch", "--show-current"));
        Assert.Equal([("first", "main", false), ("second", "first", false)], Assert.Single(await StacksAsync()));

        await UndoLastAsync();
        Assert.Equal("first", await GitAsync("branch", "--show-current"));
        Assert.False(await ExistsAsync("second"));
        Assert.Equal([("first", "main", false)], Assert.Single(await StacksAsync()));
        Assert.Contains("isn't a valid", await RefusedAsync("stack_branch_on_top", ("name", "bad..name")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Add_to_stack_puts_a_branch_on_the_top_a_restack_moves_it_there_and_undo_moves_it_back()
    {
        await StartAsync(level: AgentLevel.Local);
        await NewBranchAsync("a");
        await NewBranchAsync("b", from: "a");
        await NewBranchAsync("c"); // from main: not on b yet
        await OkAsync("create_stack", ("branches", new[] { "a", "b" }));
        var before = await GitAsync("rev-parse", "c");

        Assert.Contains("isn't in a stack", await RefusedAsync("add_to_stack", ("branch", "c"), ("stack", "c")));
        Assert.Contains("needs a restack", await OkAsync("add_to_stack", ("branch", "c"), ("stack", "a")));
        Assert.Equal([("a", "main", false), ("b", "a", false), ("c", "b", true)], Assert.Single(await StacksAsync()));
        Assert.Contains("already in a stack", await RefusedAsync("add_to_stack", ("branch", "c"), ("stack", "a")), StringComparison.OrdinalIgnoreCase);

        Assert.Equal("Restacked a: 1 branch moved.", await OkAsync("restack", ("branch", "b")));
        Assert.Equal("c", await GitAsync("branch", "--show-current"));
        Assert.Equal([("a", "main", false), ("b", "a", false), ("c", "b", false)], Assert.Single(await StacksAsync()));
        Assert.True((await _fixture.Repository.Git.RunAsync(_fixture.Repository.Path, ["merge-base", "--is-ancestor", "b", "c"])).Succeeded);
        Assert.Contains("doesn't need a restack", await RefusedAsync("restack"));

        await UndoLastAsync();
        Assert.Equal(before, await GitAsync("rev-parse", "c"));
        Assert.Equal([("a", "main", false), ("b", "a", false), ("c", "b", true)], Assert.Single(await StacksAsync()));

        Assert.Null(await _fixture.Activity.Entries.First(entry => entry.Tool == "add_to_stack" && entry.Succeeded).UndoAsync());
        Assert.Equal([("a", "main", false), ("b", "a", false)], Assert.Single(await StacksAsync()));
    }

    [Fact]
    public async Task Undoing_a_restack_keeps_commits_made_since()
    {
        await StartAsync(level: AgentLevel.Local);
        await NewBranchAsync("a");
        await NewBranchAsync("b"); // from main: not on a yet
        await OkAsync("create_stack", ("branches", new[] { "a", "b" }));
        await OkAsync("restack", ("branch", "b"));
        await _fixture.Repository.CommitFileAsync("later.txt", "later\n", "Made after the restack");
        var now = await GitAsync("rev-parse", "b");

        var entry = _fixture.Activity.Entries.First(entry => entry.Tool == "restack");
        Assert.Contains("b changed since the restack", await entry.UndoAsync());

        Assert.Equal(now, await GitAsync("rev-parse", "b"));
    }

    [Fact]
    public async Task Remove_from_stack_joins_the_branch_above_to_the_one_below_and_undo_puts_it_back()
    {
        await StartAsync(level: AgentLevel.Local);
        await NewBranchAsync("a");
        await NewBranchAsync("b", from: "a");
        await NewBranchAsync("c", from: "b");
        await OkAsync("create_stack", ("top", "c"));

        Assert.Equal("Took b out of the stack a; c now sits on a.", await OkAsync("remove_from_stack", ("branch", "b")));
        Assert.Equal([("a", "main", false), ("c", "a", false)], Assert.Single(await StacksAsync())); // b's commits stay in c
        Assert.True(await ExistsAsync("b"));

        await UndoLastAsync();
        Assert.Equal([("a", "main", false), ("b", "a", false), ("c", "b", false)], Assert.Single(await StacksAsync()));
    }

    [Fact]
    public async Task Stack_pull_requests_need_the_stack_pushed_then_open_one_per_branch_each_into_the_one_below()
    {
        await StartAsync(answer: false); // nothing here asks
        await NewBranchAsync("a");
        await NewBranchAsync("b", from: "a");
        await _fixture.Repository.CommitFileAsync("b2.txt", "b2\n", "More on b");
        await OkAsync("create_stack", ("top", "b"));

        Assert.Contains("push_stack", await RefusedAsync("create_stack_pull_requests"));
        await _fixture.Repository.RunAsync("push", "-q", "origin", "a", "b");

        Assert.Equal("Opened #1, #2 for the stack a; linked as stack #99 on GitHub.", await OkAsync("create_stack_pull_requests", ("draft", true)));
        Assert.Equal(["create a->main draft", "create b->a draft", "body #1", "body #2"], _gitHub.Calls);
        Assert.Equal(("Work on b", "b", "a"), (_gitHub.PullRequests[1].Title, _gitHub.PullRequests[1].Head, _gitHub.PullRequests[1].Base));
        Assert.All(_gitHub.Bodies.Values, body => Assert.True(body.Contains("#1") && body.Contains("#2"), body));
        Assert.Equal([1, 2], Assert.Single(_gitHub.Linked));
        Assert.Empty(_approver.Asked);

        Assert.StartsWith("Every branch of a already has a pull request", await OkAsync("create_stack_pull_requests"));
        Assert.Equal(2, _gitHub.PullRequests.Count);
    }

    [Fact]
    public async Task Sync_stack_asks_then_deletes_the_merged_branch_rebases_and_pushes_the_rest_and_retargets_its_pull_request()
    {
        await StartAsync(answer: true);
        await NewBranchAsync("a");
        await NewBranchAsync("b", from: "a");
        await OkAsync("create_stack", ("top", "b"));
        await _fixture.Repository.RunAsync("push", "-q", "origin", "a", "b");
        await OkAsync("create_stack_pull_requests");

        Assert.Contains("isn't merged", await RefusedAsync("sync_stack"));
        Assert.Empty(_approver.Asked);

        // a is merged on GitHub (a squash: main gets a new commit with a's change).
        await _fixture.Repository.RunAsync("switch", "-q", "main");
        await _fixture.Repository.CommitFileAsync("a.txt", "a\n", "Work on a (#1)");
        await _fixture.Repository.RunAsync("push", "-q", "origin", "main");
        await _fixture.Repository.RunAsync("reset", "-q", "--hard", "HEAD~1");
        await _fixture.Repository.RunAsync("switch", "-q", "b");
        _gitHub.PullRequests[0] = _gitHub.PullRequests[0] with { State = "merged" };
        _gitHub.Calls.Clear();

        Assert.Equal("Synced a: deleted a, then rebased and pushed b.", await OkAsync("sync_stack"));

        var asked = Assert.Single(_approver.Asked);
        Assert.Equal((ApprovalKind.SyncStack, "Sync stack"), (asked.Kind, asked.ConfirmLabel));
        Assert.Equal(["− a (#1, merged): deleted here and on GitHub", "b: rebased onto main and pushed"], asked.Lines);
        Assert.False(await ExistsAsync("a"));
        Assert.Equal("(none)", await OnGitHubAsync("a"));
        Assert.Equal(await GitAsync("rev-parse", "b"), await OnGitHubAsync("b"));
        Assert.Equal(await OnGitHubAsync("main"), await GitAsync("rev-parse", "b~1"));
        Assert.Equal([("b", "main", false)], Assert.Single(await StacksAsync()));
        Assert.Equal("base #2->main", _gitHub.Calls[0]);
        Assert.Contains("~~#1~~", _gitHub.Bodies[2].Replace(" ", string.Empty), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_denied_sync_deletes_nothing()
    {
        await StartAsync(answer: false);
        await NewBranchAsync("a");
        await NewBranchAsync("b", from: "a");
        await OkAsync("create_stack", ("top", "b"));
        await _fixture.Repository.RunAsync("push", "-q", "origin", "a", "b");
        await OkAsync("create_stack_pull_requests");
        _gitHub.PullRequests[0] = _gitHub.PullRequests[0] with { State = "merged" };

        Assert.Contains("denied", await RefusedAsync("sync_stack"));

        Assert.True(await ExistsAsync("a"));
        Assert.NotEqual("(none)", await OnGitHubAsync("a"));
        Assert.Equal(2, Assert.Single(await StacksAsync()).Count);
    }
}
