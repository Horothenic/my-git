using System.Text.Json;
using MyGit.Agents.Commands;

namespace MyGit.Agents.Tests;

/// <summary>Command lines, sent as the mygit program sends them: where they run, what they print, and how they end.</summary>
public sealed class CommandTests
{
    [Fact]
    public async Task A_change_works_in_the_folders_repository_and_is_in_the_activity_list()
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Local);
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Repository.Path, "docs")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "b.txt"), "two\n");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "changed\n");

        // Files are written from the folder you're in, as with git.
        Assert.Equal(new CommandResponse(0, "Staged docs/b.txt.\n"), await fixture.RunInAsync(folder, "stage", "b.txt"));
        Assert.Equal(new CommandResponse(0, "Staged a.txt.\n"), await fixture.RunInAsync(folder, "stage", "../a.txt"));
        var committed = await fixture.RunAsync("commit", "-m", "Both");

        Assert.Equal(0, committed.ExitCode);
        Assert.Matches("^Committed [0-9a-f]{7} “Both” \\(2 files\\)\\.\n$", committed.Output);
        Assert.Equal(["commit", "stage", "stage"], fixture.Activity.Entries.Select(entry => entry.Tool));
    }

    [Fact]
    public async Task A_folder_or_a_dot_stages_whats_changed_in_it()
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Local);
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Repository.Path, "docs")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "b.txt"), "b\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "c.txt"), "c\n");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "changed\n");

        Assert.Equal("Staged 2 files.\n", (await fixture.RunAsync("stage", "docs")).Output);
        Assert.Equal("Staged a.txt.\n", (await fixture.RunAsync("stage", ".")).Output);
    }

    [Fact]
    public async Task Status_reads_like_text_and_json_gives_it_as_data()
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "changed\n");

        Assert.Equal("On main, not on GitHub yet\n\nNot staged:\n  modified    a.txt\n", (await fixture.RunAsync("status")).Output);

        var data = JsonDocument.Parse((await fixture.RunAsync("status", "--json")).Output).RootElement;
        Assert.Equal("main", data.GetProperty("branch").GetString());
        Assert.Equal("a.txt", data.GetProperty("unstaged")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task Refused_and_written_wrong_end_differently()
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");

        var refused = await fixture.RunAsync("commit", "-m", "No access");
        Assert.Equal((CommandExit.Failed, string.Empty), (refused.ExitCode, refused.Output));
        Assert.Contains("can only read", refused.Error);

        var wrong = await fixture.RunAsync("switch");
        Assert.Equal(CommandExit.Usage, wrong.ExitCode);
        Assert.Contains("<branch> is missing", wrong.Error);
        Assert.Equal(CommandExit.Usage, (await fixture.RunAsync("pr", "merge", "seven")).ExitCode);
    }

    [Fact]
    public async Task Another_working_copy_isnt_mistaken_for_the_repository_around_it()
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Local);
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var worktree = Path.Combine(fixture.Repository.Path, "worktrees", "other");
        await fixture.Repository.RunAsync("worktree", "add", "-q", "-b", "other", worktree);
        await File.WriteAllTextAsync(Path.Combine(worktree, "a.txt"), "changed there\n");

        var there = await fixture.RunInAsync(worktree, "stage", "--all");
        Assert.Equal(CommandExit.Failed, there.ExitCode);
        Assert.Contains("isn't one of the folders in My Git", there.Error);
        Assert.Empty(fixture.Activity.Entries);

        // Named, it works in My Git's own, wherever it's run from.
        Assert.Contains("On main", (await fixture.RunInAsync(worktree, "status", "--repo", fixture.RepositoryName)).Output);
        Assert.Equal(CommandExit.Usage, (await fixture.RunInAsync(Path.GetTempPath(), "status")).ExitCode);
    }

    [Fact]
    public async Task Files_outside_the_repository_are_refused()
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Local);
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");

        Assert.Contains("is outside", (await fixture.RunAsync("stage", "../secret.txt")).Error);
    }

    [Fact]
    public async Task An_option_for_git_is_never_passed_on()
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Local);
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        var target = Path.Combine(fixture.Repository.Path, "written.txt");

        Assert.Equal(CommandExit.Failed, (await fixture.RunAsync("branch", "create", "new", $"--from=--output={target}")).ExitCode);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task Help_lists_the_commands_and_explains_one()
    {
        await using var fixture = await AgentServerFixture.StartAsync();

        var list = (await fixture.RunAsync("help")).Output;
        Assert.All(AgentCommand.All, command => Assert.Contains($"mygit {command.Name} ", list));
        Assert.Equal(list, (await fixture.RunAsync()).Output);

        var one = (await fixture.RunAsync("help", "push")).Output;
        Assert.StartsWith("mygit push [--force]\n", one);
        Assert.Equal(one, (await fixture.RunAsync("push", "--help")).Output);
        Assert.Contains("mygit stack restack", (await fixture.RunAsync("help", "stack")).Output);
        Assert.All(AgentCommand.All, command => Assert.StartsWith(command.Usage, CommandHelp.Of(command)));
    }
}
