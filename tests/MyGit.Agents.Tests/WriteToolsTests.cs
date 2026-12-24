using System.Text.Json;
using ModelContextProtocol.Client;
using MyGit.Core.Tests;
using static MyGit.Agents.Tests.AgentServerFixture;

namespace MyGit.Agents.Tests;

/// <summary>
/// Each tool that changes a repository, through a real MCP client: what it does, what it refuses, its log entry, and
/// its undo.
/// </summary>
public sealed class WriteToolsTests
{
    private static async Task<(AgentServerFixture Fixture, McpClient Client)> StartAsync(AgentLevel level = AgentLevel.Local)
    {
        var fixture = await AgentServerFixture.StartAsync(level);
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        return (fixture, await fixture.ConnectAsync());
    }

    private static Dictionary<string, object?> On(AgentServerFixture fixture, params (string Key, object? Value)[] arguments)
    {
        var all = new Dictionary<string, object?> { ["repository"] = fixture.RepositoryName };
        foreach (var (key, value) in arguments)
        {
            all[key] = value;
        }

        return all;
    }

    private static async Task<string> OkAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await CallAsync(client, tool, arguments);
        Assert.True(result.IsError is not true, $"{tool}: {Text(result)}");
        return Text(result);
    }

    private static async Task<string> RefusedAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await CallAsync(client, tool, arguments);
        Assert.True(result.IsError, $"{tool} should have been refused: {Text(result)}");
        return Text(result);
    }

    private static async Task<string> GitAsync(AgentServerFixture fixture, params string[] arguments) =>
        (await fixture.Repository.RunAsync(arguments)).StandardOutput.Trim();

    private static Task WriteAsync(AgentServerFixture fixture, string file, string content) =>
        File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, file), content);

    private static async Task UndoLastAsync(AgentServerFixture fixture)
    {
        var entry = fixture.Activity.Entries[0];
        Assert.True(entry.CanUndo, $"{entry.Tool} can't be undone");
        Assert.Null(await entry.UndoAsync());
        Assert.True(entry.WasUndone);
    }

    [Fact]
    public async Task A_change_says_when_it_starts_and_ends_so_the_window_can_show_it()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await GitAsync(fixture, "branch", "other");
        var said = new List<string>();
        fixture.Activity.WorkStarted += work => said.Add($"start {work.Tool} {work.Subject} {work.Agent.Name}");
        fixture.Activity.WorkEnded += work => said.Add($"end {work.Tool}");
        fixture.Activity.Added += entry => said.Add($"added {entry.Tool}");

        await OkAsync(client, "switch_branch", On(fixture, ("branch", "other")));

        Assert.Equal([$"start switch_branch other {fixture.Activity.Entries[0].Agent.Name}", "end switch_branch", "added switch_branch"], said);
    }

    [Fact]
    public async Task A_refused_change_never_shows_as_running()
    {
        var (fixture, client) = await StartAsync(AgentLevel.Read);
        await using var _ = fixture;
        var started = 0;
        fixture.Activity.WorkStarted += _ => started++;

        await RefusedAsync(client, "create_branch", On(fixture, ("name", "b")));

        Assert.Equal(0, started);
    }

    [Theory]
    [InlineData("stage")]
    [InlineData("commit")]
    [InlineData("create_branch")]
    [InlineData("stash")]
    public async Task A_read_only_agent_is_refused_and_the_refusal_is_logged(string tool)
    {
        var (fixture, client) = await StartAsync(AgentLevel.Read);
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");

        var message = await RefusedAsync(client, tool, On(fixture, ("all", true), ("message", "m"), ("name", "b")));

        Assert.Contains("can only read", message);
        Assert.Contains("Settings > Agents", message);
        var entry = Assert.Single(fixture.Activity.Entries);
        Assert.Equal((tool, "test agent", false, false), (entry.Tool, entry.Agent.Name, entry.Succeeded, entry.CanUndo));
        // Nothing changed: a.txt is still only modified, nothing staged or stashed, no new branch.
        Assert.Equal("a.txt", await GitAsync(fixture, "diff", "--name-only"));
        Assert.Equal("", await GitAsync(fixture, "diff", "--cached", "--name-only"));
        Assert.Equal("", await GitAsync(fixture, "stash", "list"));
        Assert.Equal("main", await GitAsync(fixture, "branch", "--format=%(refname:short)"));
    }

    [Fact]
    public async Task Stage_stages_the_files_asked_for_and_undo_unstages_them()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");
        await WriteAsync(fixture, "b.txt", "new\n");

        var text = await OkAsync(client, "stage", On(fixture, ("paths", new[] { "b.txt" })));

        Assert.Equal("Staged b.txt.", text);
        Assert.Equal("b.txt", await GitAsync(fixture, "diff", "--cached", "--name-only"));
        Assert.Equal("a.txt", await GitAsync(fixture, "diff", "--name-only"));
        var entry = fixture.Activity.Entries[0];
        Assert.Equal(("stage", "Staged b.txt", true), (entry.Tool, entry.Summary, entry.Succeeded));

        await UndoLastAsync(fixture);
        Assert.Contains("?? b.txt", await GitAsync(fixture, "status", "--porcelain"));
    }

    [Fact]
    public async Task Stage_all_and_unstage_all_with_undo()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");
        await WriteAsync(fixture, "b.txt", "new\n");

        Assert.Equal("Staged 2 files.", await OkAsync(client, "stage", On(fixture, ("all", true))));
        Assert.Equal("", await GitAsync(fixture, "diff", "--name-only"));

        Assert.Equal("Unstaged 2 files.", await OkAsync(client, "unstage", On(fixture, ("all", true))));
        Assert.Equal("", await GitAsync(fixture, "diff", "--cached", "--name-only"));

        await UndoLastAsync(fixture); // the unstage: staged again
        Assert.Equal("a.txt\nb.txt", (await GitAsync(fixture, "diff", "--cached", "--name-only")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Stage_refuses_a_file_without_changes_or_no_files_at_all()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;

        Assert.Contains("a.txt has no unstaged changes", await RefusedAsync(client, "stage", On(fixture, ("paths", new[] { "a.txt" }))));
        Assert.Contains("Pass the files' paths", await RefusedAsync(client, "stage", On(fixture)));
        Assert.Contains("no changes to stage", await RefusedAsync(client, "stage", On(fixture, ("all", true))));
        Assert.All(fixture.Activity.Entries, entry => Assert.False(entry.Succeeded));
    }

    [Fact]
    public async Task Commit_commits_whats_staged_and_undo_takes_it_back_keeping_it_staged()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");
        await fixture.Repository.RunAsync("add", "a.txt");
        var before = await GitAsync(fixture, "rev-parse", "HEAD");

        var text = await OkAsync(client, "commit", On(fixture, ("message", "Fix the thing\n\nWith a reason.")));

        Assert.Matches("^Committed [0-9a-f]{7} “Fix the thing” \\(1 file\\)\\.$", text);
        Assert.Equal("Fix the thing\n\nWith a reason.", (await GitAsync(fixture, "log", "-1", "--format=%B")).ReplaceLineEndings("\n"));
        Assert.True(fixture.Activity.Entries[0].CanUndo);

        await UndoLastAsync(fixture);
        Assert.Equal(before, await GitAsync(fixture, "rev-parse", "HEAD"));
        Assert.Equal("a.txt", await GitAsync(fixture, "diff", "--cached", "--name-only"));
    }

    [Fact]
    public async Task Commit_refuses_without_a_message_or_anything_staged()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");

        Assert.Contains("Nothing is staged", await RefusedAsync(client, "commit", On(fixture, ("message", "Something"))));
        await fixture.Repository.RunAsync("add", "a.txt");
        Assert.Contains("Write a commit message", await RefusedAsync(client, "commit", On(fixture, ("message", "  "))));
        Assert.Equal("First", await GitAsync(fixture, "log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task Amend_replaces_the_last_commit_but_not_one_already_pushed()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await fixture.Repository.CommitFileAsync("b.txt", "b\n", "Second");
        await WriteAsync(fixture, "b.txt", "bb\n");
        await fixture.Repository.RunAsync("add", "b.txt");

        Assert.StartsWith("Amended", await OkAsync(client, "commit", On(fixture, ("message", "Second, better"), ("amend", true))));
        Assert.Equal("Second, better", await GitAsync(fixture, "log", "-1", "--format=%s"));
        Assert.Equal("2", await GitAsync(fixture, "rev-list", "--count", "HEAD"));
        Assert.False(fixture.Activity.Entries[0].CanUndo);

        var remote = TempRepository.CreateEmptyFolder();
        try
        {
            await fixture.Repository.Git.RunCheckedAsync(remote, ["init", "--bare", "-q"]);
            await fixture.Repository.RunAsync("remote", "add", "origin", remote);
            await fixture.Repository.RunAsync("push", "-q", "-u", "origin", "main");

            Assert.Contains("already pushed", await RefusedAsync(client, "commit", On(fixture, ("message", "Again"), ("amend", true))));
            Assert.Equal("Second, better", await GitAsync(fixture, "log", "-1", "--format=%s"));
        }
        finally
        {
            TempRepository.DeleteFolder(remote);
        }
    }

    [Fact]
    public async Task Create_branch_switches_to_it_and_undo_goes_back_and_deletes_it()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;

        Assert.Equal("Created fix-login and switched to it.", await OkAsync(client, "create_branch", On(fixture, ("name", "fix-login"))));
        Assert.Equal("fix-login", await GitAsync(fixture, "branch", "--show-current"));

        await UndoLastAsync(fixture);
        Assert.Equal("main", await GitAsync(fixture, "branch", "--show-current"));
        Assert.Equal("main", await GitAsync(fixture, "branch", "--format=%(refname:short)"));
    }

    [Fact]
    public async Task Undoing_a_branch_that_got_commits_since_keeps_it()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await OkAsync(client, "create_branch", On(fixture, ("name", "work")));
        await fixture.Repository.CommitFileAsync("w.txt", "w\n", "Work");
        var entry = fixture.Activity.Entries[0];

        var problem = await entry.UndoAsync();

        Assert.Contains("has new commits since", problem);
        Assert.False(entry.WasUndone);
        Assert.Contains("work", await GitAsync(fixture, "branch", "--format=%(refname:short)"));
    }

    [Fact]
    public async Task Create_branch_without_switching_and_bad_names()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;

        Assert.Equal("Created later.", await OkAsync(client, "create_branch", On(fixture, ("name", "later"), ("switch_to_it", false))));
        Assert.Equal("main", await GitAsync(fixture, "branch", "--show-current"));
        Assert.Contains("already exists", await RefusedAsync(client, "create_branch", On(fixture, ("name", "later"))));
        Assert.Contains("isn't a valid branch name", await RefusedAsync(client, "create_branch", On(fixture, ("name", "has space"))));
    }

    [Fact]
    public async Task Switch_branch_switches_and_undo_switches_back()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await fixture.Repository.RunAsync("branch", "other");

        Assert.Equal("Switched to other.", await OkAsync(client, "switch_branch", On(fixture, ("branch", "other"))));
        Assert.Equal("other", await GitAsync(fixture, "branch", "--show-current"));
        Assert.Contains("already on other", await RefusedAsync(client, "switch_branch", On(fixture, ("branch", "other"))));
        Assert.Contains("There's no branch \"nope\"", await RefusedAsync(client, "switch_branch", On(fixture, ("branch", "nope"))));
        Assert.Equal([false, false, true], fixture.Activity.Entries.Select(entry => entry.Succeeded));

        Assert.Null(await fixture.Activity.Entries[^1].UndoAsync());
        Assert.Equal("main", await GitAsync(fixture, "branch", "--show-current"));
    }

    [Fact]
    public async Task Switch_branch_stops_for_changes_it_would_overwrite_unless_asked_to_stash()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await fixture.Repository.RunAsync("switch", "-q", "-c", "other");
        await fixture.Repository.CommitFileAsync("a.txt", "other's\n", "Other");
        await fixture.Repository.RunAsync("switch", "-q", "main");
        await WriteAsync(fixture, "a.txt", "mine, uncommitted\n");

        Assert.Contains("stash=true", await RefusedAsync(client, "switch_branch", On(fixture, ("branch", "other"))));
        Assert.Equal("main", await GitAsync(fixture, "branch", "--show-current"));

        var text = await OkAsync(client, "switch_branch", On(fixture, ("branch", "other"), ("stash", true)));

        Assert.Equal("other", await GitAsync(fixture, "branch", "--show-current"));
        Assert.Contains("stayed in the stash", text); // the change clashes with other's a.txt
        Assert.Single((await GitAsync(fixture, "stash", "list")).Split('\n'));
    }

    [Fact]
    public async Task Switch_branch_checks_out_a_GitHub_branch_as_a_tracking_branch()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        var remote = TempRepository.CreateEmptyFolder();
        try
        {
            await fixture.Repository.Git.RunCheckedAsync(remote, ["init", "--bare", "-q"]);
            await fixture.Repository.RunAsync("remote", "add", "origin", remote);
            await fixture.Repository.RunAsync("push", "-q", "origin", "main:fix-login");
            await fixture.Repository.RunAsync("fetch", "-q", "origin");

            var text = await OkAsync(client, "switch_branch", On(fixture, ("branch", "origin/fix-login")));

            Assert.Equal("Checked out origin/fix-login as fix-login and switched to it.", text);
            Assert.Equal("origin/fix-login", await GitAsync(fixture, "rev-parse", "--abbrev-ref", "fix-login@{u}"));
        }
        finally
        {
            TempRepository.DeleteFolder(remote);
        }
    }

    [Fact]
    public async Task Rename_branch_and_undo()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await GitAsync(fixture, "branch", "old");

        Assert.Equal("Renamed old to new.", await OkAsync(client, "rename_branch", On(fixture, ("branch", "old"), ("new_name", "new"))));
        Assert.Equal("main\nnew", (await GitAsync(fixture, "branch", "--format=%(refname:short)")).ReplaceLineEndings("\n"));
        Assert.Contains("no local branch \"old\"", await RefusedAsync(client, "rename_branch", On(fixture, ("branch", "old"), ("new_name", "x"))));
        Assert.Contains("already exists", await RefusedAsync(client, "rename_branch", On(fixture, ("branch", "new"), ("new_name", "main"))));

        Assert.Null(await fixture.Activity.Entries.First(entry => entry.Succeeded).UndoAsync());
        Assert.Equal("main\nold", (await GitAsync(fixture, "branch", "--format=%(refname:short)")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Delete_branch_keeps_unmerged_work_unless_forced_and_undo_brings_it_back()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await GitAsync(fixture, "switch", "-c", "work");
        await fixture.Repository.CommitFileAsync("w.txt", "w\n", "Work");
        var tip = await GitAsync(fixture, "rev-parse", "HEAD");
        Assert.Contains("You're on work", await RefusedAsync(client, "delete_branch", On(fixture, ("branch", "work"))));
        await GitAsync(fixture, "switch", "main");

        Assert.Contains("force=true", await RefusedAsync(client, "delete_branch", On(fixture, ("branch", "work"))));
        await OkAsync(client, "delete_branch", On(fixture, ("branch", "work"), ("force", true)));
        Assert.Equal("main", await GitAsync(fixture, "branch", "--format=%(refname:short)"));

        await UndoLastAsync(fixture);
        Assert.Equal(tip, await GitAsync(fixture, "rev-parse", "work"));
    }

    [Fact]
    public async Task Delete_branch_leaves_stacks_alone()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await GitAsync(fixture, "branch", "bottom");
        await GitAsync(fixture, "branch", "base");
        await GitAsync(fixture, "config", "branch.bottom.mygit-parent", "base");

        Assert.Contains("is in a stack", await RefusedAsync(client, "delete_branch", On(fixture, ("branch", "bottom"))));
        Assert.Contains("bottom is stacked on base", await RefusedAsync(client, "delete_branch", On(fixture, ("branch", "base"))));
    }

    [Fact]
    public async Task Stage_and_unstage_only_some_hunks_and_undo()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await GitAsync(fixture, "config", "core.autocrlf", "false");
        var lines = Enumerable.Range(1, 20).Select(number => $"line {number}").ToArray();
        await fixture.Repository.CommitFileAsync("long.txt", string.Join('\n', lines) + "\n", "Long");
        lines[1] = "TWO";
        lines[17] = "EIGHTEEN";
        await WriteAsync(fixture, "long.txt", string.Join('\n', lines) + "\n");
        var diff = await OkAsync(client, "get_diff", On(fixture, ("path", "long.txt")));
        var headers = diff.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("@@", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, headers.Length);

        Assert.Equal("Staged 1 hunk of long.txt.", await OkAsync(client, "stage", On(fixture, ("paths", new[] { "long.txt" }), ("hunks", new[] { headers[1] }))));
        var staged = await GitAsync(fixture, "show", ":long.txt");
        Assert.Contains("EIGHTEEN", staged);
        Assert.DoesNotContain("TWO", staged);

        await UndoLastAsync(fixture);
        Assert.Equal("", await GitAsync(fixture, "diff", "--cached"));

        await OkAsync(client, "stage", On(fixture, ("all", true)));
        await OkAsync(client, "unstage", On(fixture, ("paths", new[] { "long.txt" }), ("hunks", new[] { headers[0] })));
        Assert.DoesNotContain("TWO", await GitAsync(fixture, "show", ":long.txt"));
        Assert.Contains("EIGHTEEN", await GitAsync(fixture, "show", ":long.txt"));

        Assert.Contains("no hunk", await RefusedAsync(client, "stage", On(fixture, ("paths", new[] { "long.txt" }), ("hunks", new[] { "@@ -99,1 +99,1 @@" }))));
        Assert.Contains("exactly one path", await RefusedAsync(client, "stage", On(fixture, ("hunks", new[] { headers[0] }))));
    }

    [Fact]
    public async Task Stash_list_and_pop_and_undoing_a_stash_brings_it_back()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");
        await WriteAsync(fixture, "new.txt", "new\n");

        Assert.Equal("Stashed the changes as “halfway”.", await OkAsync(client, "stash", On(fixture, ("message", "halfway"))));
        Assert.Equal("", await GitAsync(fixture, "status", "--porcelain"));
        Assert.Contains("no changes to stash", await RefusedAsync(client, "stash", On(fixture)));

        var list = Json(await CallAsync(client, "list_stashes", On(fixture)));
        var stash = Assert.Single(list.EnumerateArray());
        Assert.Equal((0, "halfway", "main"), (stash.GetProperty("index").GetInt32(), stash.GetProperty("message").GetString(), stash.GetProperty("branch").GetString()));

        var stashed = fixture.Activity.Entries.First(entry => entry.Succeeded && entry.Tool == "stash");
        Assert.Null(await stashed.UndoAsync());
        Assert.Contains("new.txt", await GitAsync(fixture, "status", "--porcelain"));
        Assert.Equal("", await GitAsync(fixture, "stash", "list"));

        await OkAsync(client, "stash", On(fixture));
        Assert.StartsWith("Brought back the stash", await OkAsync(client, "pop_stash", On(fixture)));
        Assert.Contains("a.txt", await GitAsync(fixture, "status", "--porcelain"));
        Assert.Contains("no stashes", await RefusedAsync(client, "pop_stash", On(fixture)));
    }

    [Fact]
    public async Task Pop_stash_that_clashes_says_so_and_keeps_the_stash()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "stashed\n");
        await OkAsync(client, "stash", On(fixture));
        await fixture.Repository.CommitFileAsync("a.txt", "committed\n", "Second");

        // The files did change, so it's told as what happened, not as an error.
        Assert.Contains("clashes with the files as they are now", await OkAsync(client, "pop_stash", On(fixture)));

        Assert.StartsWith("UU a.txt", await GitAsync(fixture, "status", "--porcelain"));
        Assert.NotEqual("", await GitAsync(fixture, "stash", "list"));
    }

    [Fact]
    public async Task Each_change_is_logged_newest_first_and_undoes_only_once()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");
        await OkAsync(client, "stage", On(fixture, ("all", true)));
        await OkAsync(client, "commit", On(fixture, ("message", "Change a")));
        await OkAsync(client, "get_status", On(fixture)); // reads aren't logged

        Assert.Equal(["commit", "stage"], fixture.Activity.Entries.Select(entry => entry.Tool));
        Assert.All(fixture.Activity.Entries, entry => Assert.Equal(fixture.RepositoryName, entry.Repository));

        var commit = fixture.Activity.Entries[0];
        Assert.Null(await commit.UndoAsync());
        Assert.Equal("This can't be undone.", await commit.UndoAsync());
        Assert.False(commit.CanUndo);
    }

    [Fact]
    public async Task Discard_keeps_a_backup_in_the_stash_list_and_undo_brings_the_changes_back()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        await WriteAsync(fixture, "a.txt", "changed\n");
        await WriteAsync(fixture, "new.txt", "new\n");
        await WriteAsync(fixture, "keep.txt", "keep\n");
        Assert.Contains("nope.txt has no changes", await RefusedAsync(client, "discard", On(fixture, ("paths", new[] { "a.txt", "nope.txt" }))));

        Assert.Equal("Discarded 2 files (backup in the stash list).", await OkAsync(client, "discard", On(fixture, ("paths", new[] { "a.txt", "new.txt" }))));

        Assert.Equal("one\n", (await File.ReadAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"))).ReplaceLineEndings("\n"));
        Assert.False(File.Exists(Path.Combine(fixture.Repository.Path, "new.txt")));
        Assert.Equal("?? keep.txt", await GitAsync(fixture, "status", "--porcelain"));
        Assert.Contains("backup of what test agent discarded", await GitAsync(fixture, "stash", "list"));

        await UndoLastAsync(fixture);
        Assert.Equal("changed\n", (await File.ReadAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"))).ReplaceLineEndings("\n"));
        Assert.True(File.Exists(Path.Combine(fixture.Repository.Path, "new.txt")));
        Assert.Equal("", await GitAsync(fixture, "stash", "list"));
    }

    [Fact]
    public async Task Discard_all_and_its_refusals()
    {
        var (fixture, client) = await StartAsync();
        await using var _ = fixture;
        Assert.Contains("no changes to discard", await RefusedAsync(client, "discard", On(fixture, ("all", true))));
        await WriteAsync(fixture, "a.txt", "changed\n");
        Assert.Contains("Pass the files' paths", await RefusedAsync(client, "discard", On(fixture)));

        Assert.Equal("Discarded a.txt (backup in the stash list).", await OkAsync(client, "discard", On(fixture, ("all", true))));
        Assert.Equal("", await GitAsync(fixture, "status", "--porcelain"));
    }
}
