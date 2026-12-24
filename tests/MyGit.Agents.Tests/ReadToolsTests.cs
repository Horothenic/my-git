using System.Text.Json;
using MyGit.Agents.Commands;
using MyGit.Core.Repositories;
using MyGit.Core.Tests;
using static MyGit.Agents.Tests.AgentServerFixture;

namespace MyGit.Agents.Tests;

/// <summary>Each command that only reads, run as a command line against a real repository.</summary>
public sealed class ReadToolsTests
{
    [Fact]
    public async Task List_repositories_gives_the_name_path_and_branch()
    {
        await using var fixture = await StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");

        var result = Json(await fixture.CallAsync("list_repositories", []));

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

        var status = Json(await fixture.CallAsync("get_status", new() { ["repository"] = fixture.RepositoryName }));

        Assert.Equal("main", status.GetProperty("branch").GetString());
        var staged = Assert.Single(status.GetProperty("staged").EnumerateArray());
        Assert.Equal(("b.txt", "Added"), (staged.GetProperty("path").GetString(), staged.GetProperty("kind").GetString()));
        Assert.Equal(
            [("a.txt", "Modified"), ("c.txt", "Untracked")],
            status.GetProperty("unstaged").EnumerateArray().Select(file => (file.GetProperty("path").GetString(), file.GetProperty("kind").GetString())).Order());
    }

    [Fact]
    public async Task Get_status_tells_a_merge_that_stopped_on_conflicts()
    {
        await using var fixture = await StartAsync();
        var repository = fixture.Repository;
        await repository.CommitFileAsync("a.txt", "one\n", "First");
        await repository.RunAsync("switch", "-c", "other");
        await repository.CommitFileAsync("a.txt", "other\n", "Other");
        await repository.RunAsync("switch", "main");
        await repository.CommitFileAsync("a.txt", "main\n", "Main");

        var before = Json(await fixture.CallAsync("get_status", new() { ["repository"] = fixture.RepositoryName }));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("operation").ValueKind);
        await repository.Git.RunAsync(repository.Path, ["merge", "other"]); // stops, so it "fails"

        var status = Json(await fixture.CallAsync("get_status", new() { ["repository"] = fixture.RepositoryName }));

        Assert.Equal("Merge", status.GetProperty("operation").GetProperty("kind").GetString());
        Assert.Contains("Conflicted", status.GetProperty("unstaged").EnumerateArray().Select(file => file.GetProperty("kind").GetString()));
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

        var stacks = Json(await fixture.CallAsync("list_stacks", new() { ["repository"] = fixture.RepositoryName }));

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

        foreach (var repository in new[] { "elsewhere", other.Path })
        {
            var result = await fixture.CallAsync("get_status", new() { ["repository"] = repository });

            Assert.Equal(CommandExit.Failed, result.ExitCode);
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

        var status = Json(await fixture.CallAsync("get_status", new() { ["repository"] = fixture.Repository.Path + Path.DirectorySeparatorChar }));

        Assert.Equal("main", status.GetProperty("branch").GetString());
    }
}
