using System.Text.Json;
using MyGit.Core.Repositories;
using MyGit.Core.Tests;
using static MyGit.Agents.Tests.AgentServerFixture;

namespace MyGit.Agents.Tests;

/// <summary>Each read-only tool, called through a real MCP client against a real repository.</summary>
public sealed class ReadToolsTests
{
    [Fact]
    public async Task Lists_exactly_these_tools_and_marks_which_only_read()
    {
        await using var fixture = await StartAsync();
        var client = await fixture.ConnectAsync();

        var tools = (await client.ListToolsAsync()).ToDictionary(tool => tool.Name);

        string[] reading = ["get_commit", "get_diff", "get_log", "get_status", "list_branches", "list_pull_requests", "list_repositories", "list_stacks", "list_stashes"];
        string[] local = ["add_to_stack", "commit", "create_branch", "create_stack", "fetch", "pop_stash", "pull", "remove_from_stack", "restack", "stack_branch_on_top", "stage", "stash", "switch_branch", "unstage"];
        string[] outward = ["create_pull_request", "create_stack_pull_requests", "push", "push_stack"];
        string[] destructive = ["delete_github_branch", "discard", "merge_pull_request", "merge_stack", "sync_stack"];
        Assert.Equal(reading.Concat(local).Concat(outward).Concat(destructive).Order(StringComparer.Ordinal), tools.Keys.Order(StringComparer.Ordinal));
        Assert.All(reading, name => Assert.True(tools[name].ProtocolTool.Annotations?.ReadOnlyHint, $"{name} isn't marked read-only"));
        Assert.All(local.Concat(outward), name =>
        {
            Assert.False(tools[name].ProtocolTool.Annotations?.ReadOnlyHint ?? false, $"{name} is marked read-only");
            Assert.False(tools[name].ProtocolTool.Annotations?.DestructiveHint ?? true, $"{name} isn't marked non-destructive");
        });
        Assert.All(destructive, name => Assert.True(tools[name].ProtocolTool.Annotations?.DestructiveHint, $"{name} isn't marked destructive"));
        Assert.All(local.Append("discard"), name => Assert.Contains("Read and local changes", tools[name].Description));
        Assert.All(outward.Concat(destructive).Where(name => name != "discard"), name => Assert.Contains("\"Everything\"", tools[name].Description));
        // The critical ones say they ask first.
        Assert.All(["push_stack", "merge_pull_request", "merge_stack", "delete_github_branch", "sync_stack"], name => Assert.Contains("asked in My Git", tools[name].Description));
        Assert.All(tools.Values, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Description), $"{tool.Name} has no description"));
    }

    [Fact]
    public async Task List_repositories_gives_the_name_path_and_branch()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var client = await fixture.ConnectAsync();

        var result = Json(await CallAsync(client, "list_repositories", []));

        var repository = Assert.Single(result.EnumerateArray());
        Assert.Equal(fixture.RepositoryName, repository.GetProperty("name").GetString());
        Assert.Equal(fixture.Repository.Path, repository.GetProperty("path").GetString());
        Assert.Equal("main", repository.GetProperty("branch").GetString());
        Assert.True(repository.GetProperty("exists").GetBoolean());
    }

    [Fact]
    public async Task Get_status_lists_staged_and_unstaged_files()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "one\ntwo\n");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "b.txt"), "new\n");
        await fixture.Repository.RunAsync("add", "b.txt");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "c.txt"), "untracked\n");
        var client = await fixture.ConnectAsync();

        var status = Json(await CallAsync(client, "get_status", new() { ["repository"] = fixture.RepositoryName }));

        Assert.Equal("main", status.GetProperty("branch").GetString());
        var staged = Assert.Single(status.GetProperty("staged").EnumerateArray());
        Assert.Equal(("b.txt", "Added"), (staged.GetProperty("path").GetString(), staged.GetProperty("kind").GetString()));
        Assert.Equal(
            [("a.txt", "Modified"), ("c.txt", "Untracked")],
            status.GetProperty("unstaged").EnumerateArray().Select(file => (file.GetProperty("path").GetString(), file.GetProperty("kind").GetString())).Order());
    }

    [Fact]
    public async Task Get_diff_gives_a_unified_diff_of_unstaged_or_staged_changes()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\ntwo\n", "First");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "one\nTWO\n");
        await fixture.Repository.RunAsync("add", "a.txt");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "one\nTWO\nthree\n");
        var client = await fixture.ConnectAsync();

        var unstaged = Text(await CallAsync(client, "get_diff", new() { ["repository"] = fixture.RepositoryName, ["path"] = "a.txt" }));
        var staged = Text(await CallAsync(client, "get_diff", new() { ["repository"] = fixture.RepositoryName, ["path"] = "a.txt", ["staged"] = true }));

        Assert.Contains("+three", unstaged);
        Assert.DoesNotContain("-two", unstaged);
        Assert.Contains("-two", staged);
        Assert.Contains("+TWO", staged);
        Assert.DoesNotContain("three", staged);
        Assert.StartsWith("--- a.txt", staged);
        Assert.Contains("@@ ", staged);
    }

    [Fact]
    public async Task Get_diff_of_a_file_without_changes_is_an_error_that_says_so()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var client = await fixture.ConnectAsync();

        var result = await CallAsync(client, "get_diff", new() { ["repository"] = fixture.RepositoryName, ["path"] = "a.txt" });

        Assert.True(result.IsError);
        Assert.Contains("no unstaged changes", Text(result));
    }

    [Fact]
    public async Task Get_log_lists_commits_newest_first_with_their_branches()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await fixture.Repository.CommitFileAsync("a.txt", "two\n", "Second");
        await fixture.Repository.CommitFileAsync("a.txt", "three\n", "Third");
        var client = await fixture.ConnectAsync();

        var log = Json(await CallAsync(client, "get_log", new() { ["repository"] = fixture.RepositoryName, ["count"] = 2 }));

        var commits = log.EnumerateArray().ToList();
        Assert.Equal(["Third", "Second"], commits.Select(commit => commit.GetProperty("subject").GetString()));
        Assert.Contains("main", commits[0].GetProperty("refs").EnumerateArray().Select(label => label.GetString()));
        Assert.Equal(40, commits[0].GetProperty("sha").GetString()!.Length);

        var older = Json(await CallAsync(client, "get_log", new() { ["repository"] = fixture.RepositoryName, ["skip"] = 2 }));
        Assert.Equal(["First"], older.EnumerateArray().Select(commit => commit.GetProperty("subject").GetString()));
    }

    [Fact]
    public async Task Get_commit_gives_the_message_files_and_a_files_diff()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "one\ntwo\n");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "b.txt"), "bee\n");
        await fixture.Repository.RunAsync("add", ".");
        await fixture.Repository.RunAsync("commit", "-m", "Second\n\nWith a body.");
        var client = await fixture.ConnectAsync();

        var commit = Json(await CallAsync(client, "get_commit", new() { ["repository"] = fixture.RepositoryName, ["commit"] = "HEAD", ["path"] = "a.txt" }));

        Assert.Contains("With a body.", commit.GetProperty("message").GetString());
        Assert.Equal(["a.txt", "b.txt"], commit.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()));
        Assert.Single(commit.GetProperty("parents").EnumerateArray());
        Assert.Contains("+two", commit.GetProperty("diff").GetString());

        var noDiff = Json(await CallAsync(client, "get_commit", new() { ["repository"] = fixture.RepositoryName, ["commit"] = "HEAD" }));
        Assert.Equal(JsonValueKind.Null, noDiff.GetProperty("diff").ValueKind);
    }

    [Fact]
    public async Task Get_commit_of_something_that_isnt_a_commit_is_an_error()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var client = await fixture.ConnectAsync();

        var result = await CallAsync(client, "get_commit", new() { ["repository"] = fixture.RepositoryName, ["commit"] = "no-such-branch" });

        Assert.True(result.IsError);
        Assert.Contains("no-such-branch", Text(result));
    }

    [Fact]
    public async Task Get_commit_never_passes_an_option_to_git()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var client = await fixture.ConnectAsync();
        var target = Path.Combine(fixture.Repository.Path, "written.txt");

        // "git show --output=file" writes the file: an agent that can only read must not get there.
        var result = await CallAsync(client, "get_commit", new() { ["repository"] = fixture.RepositoryName, ["commit"] = $"--output={target}" });

        Assert.True(result.IsError);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task List_branches_shows_the_current_one_and_the_others()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await fixture.Repository.RunAsync("branch", "feature");
        var client = await fixture.ConnectAsync();

        var branches = Json(await CallAsync(client, "list_branches", new() { ["repository"] = fixture.RepositoryName }));

        var local = branches.GetProperty("local").EnumerateArray().ToDictionary(branch => branch.GetProperty("name").GetString()!);
        Assert.Equal(["feature", "main"], local.Keys.Order());
        Assert.True(local["main"].GetProperty("isCurrent").GetBoolean());
        Assert.False(local["feature"].GetProperty("isCurrent").GetBoolean());
        Assert.Equal("First", local["feature"].GetProperty("lastCommit").GetString());
        Assert.Empty(branches.GetProperty("remote").EnumerateArray());
    }

    [Fact]
    public async Task List_stacks_shows_each_stack_bottom_first()
    {
        await using var fixture = await StartAsync();
        var repository = fixture.Repository;
        await repository.CommitFileAsync("a.txt", "one\n", "First");
        await repository.RunAsync("switch", "-c", "bottom");
        await repository.CommitFileAsync("b.txt", "b\n", "Bottom work");
        await repository.RunAsync("switch", "-c", "top");
        await repository.CommitFileAsync("c.txt", "c\n", "Top work");
        await repository.CommitFileAsync("c.txt", "cc\n", "More top work");
        await repository.RunAsync("config", "branch.bottom.mygit-parent", "main");
        await repository.RunAsync("config", "branch.top.mygit-parent", "bottom");
        var client = await fixture.ConnectAsync();

        var stacks = Json(await CallAsync(client, "list_stacks", new() { ["repository"] = fixture.RepositoryName }));

        var stack = Assert.Single(stacks.EnumerateArray());
        Assert.Equal("main", stack.GetProperty("trunk").GetString());
        Assert.False(stack.GetProperty("needsRestack").GetBoolean());
        Assert.Equal(
            [("bottom", "main", 1), ("top", "bottom", 2)],
            stack.GetProperty("branches").EnumerateArray().Select(branch =>
                (branch.GetProperty("name").GetString(), branch.GetProperty("parent").GetString(), branch.GetProperty("commitCount").GetInt32())));
    }

    [Fact]
    public async Task A_repository_not_in_My_Git_is_refused_and_the_error_names_the_ones_there_are()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        using var other = await TempRepository.CreateAsync();
        var client = await fixture.ConnectAsync();

        foreach (var repository in new[] { "elsewhere", other.Path })
        {
            var result = await CallAsync(client, "get_status", new() { ["repository"] = repository });

            Assert.True(result.IsError);
            Assert.Contains("isn't one of the repositories in My Git", Text(result));
            Assert.Contains(fixture.RepositoryName, Text(result));
        }
    }

    [Fact]
    public void Two_repositories_with_the_same_name_are_told_apart_by_path()
    {
        var one = RepositoryInfo.FromPath(Path.Combine(Path.GetTempPath(), "one", "game"));
        var two = RepositoryInfo.FromPath(Path.Combine(Path.GetTempPath(), "two", "game"));
        var repositories = new AgentRepositories(() => [one, two]);

        var problem = Assert.Throws<AgentToolException>(() => repositories.Find("game")).Message;

        Assert.Contains(one.Path, problem);
        Assert.Contains(two.Path, problem);
        Assert.Equal(two.Path, repositories.Find(two.Path).Path);
    }

    [Fact]
    public async Task A_repository_can_also_be_named_by_its_path()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var client = await fixture.ConnectAsync();

        var status = Json(await CallAsync(client, "get_status", new() { ["repository"] = fixture.Repository.Path + Path.DirectorySeparatorChar }));

        Assert.Equal("main", status.GetProperty("branch").GetString());
    }
}
