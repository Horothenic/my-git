using MyGit.Agents.Commands;

namespace MyGit.Agents.Tests;

/// <summary>Taking "mygit …" apart, and the list of commands.</summary>
public sealed class CommandLineTests
{
    [Fact]
    public void These_are_the_commands()
    {
        string[] expected =
        [
            "abort", "branch create", "branch delete", "branch delete-github", "branch rename", "commit", "continue", "discard", "fetch",
            "pr create", "pr list", "pr merge", "pr view", "pull", "push", "repos", "stack add", "stack create", "stack list", "stack merge",
            "stack on-top", "stack prs", "stack push", "stack remove", "stack restack", "stack sync", "stage", "stash", "stash pop", "status",
            "switch", "unstage",
        ];

        Assert.Equal(expected, AgentCommand.All.Select(command => command.Name).Order(StringComparer.Ordinal));
        Assert.All(AgentCommand.All, command => Assert.False(string.IsNullOrWhiteSpace(command.Summary)));
        Assert.All(AgentCommand.All.SelectMany(command => command.Options.Concat(command.Arguments)), parameter => Assert.NotEmpty(parameter.Description));
    }

    // What it needs and that it asks are in the help, so an agent knows before it tries.
    [Fact]
    public void The_help_says_what_a_change_needs_and_when_the_user_is_asked()
    {
        string[] reading = ["pr list", "pr view", "repos", "stack list", "status"];
        string[] onGitHub = ["branch delete-github", "pr create", "pr merge", "push", "stack merge", "stack prs", "stack push", "stack sync"];
        string[] asking = ["abort", "branch delete-github", "pr merge", "stack merge", "stack push", "stack sync"];
        Assert.All(AgentCommand.All.Where(command => !reading.Contains(command.Name)), command =>
            Assert.Contains(onGitHub.Contains(command.Name) ? "\"Everything\" access" : "\"Read and local changes\" access", command.Details));
        Assert.All(asking, name => Assert.Contains("asked in My Git", AgentCommand.All.Single(command => command.Name == name).Details));
    }

    [Theory]
    [InlineData("branch rename", "mygit branch rename <branch> <new-name>")]
    [InlineData("stage", "mygit stage [<paths>...] [--all] [--hunk <value>...]")]
    [InlineData("branch create", "mygit branch create <name> [--from <value>] [--stay]")]
    [InlineData("pr merge", "mygit pr merge <number> [--method <value>]")]
    public void The_usage_comes_from_the_method(string name, string usage) =>
        Assert.Equal(usage, AgentCommand.All.Single(command => command.Name == name).Usage);

    [Fact]
    public void Options_can_go_anywhere_and_be_written_both_ways()
    {
        var line = CommandLine.Parse(["pr", "merge", "--method=squash", "12", "--json", "--repo", "my-git", "--wait", "5"]);

        Assert.Equal("pr merge", line.Command.Name);
        Assert.Equal(["12"], Given(line, "number"));
        Assert.Equal(["squash"], Given(line, "method"));
        Assert.True(line.Json);
        Assert.Equal("my-git", line.Repository);
        Assert.Equal(TimeSpan.FromSeconds(5), line.Wait);
    }

    [Fact]
    public void The_longest_name_wins_and_a_list_takes_the_rest()
    {
        Assert.Equal("stash pop", CommandLine.Parse(["stash", "pop"]).Command.Name);
        Assert.Equal("stash", CommandLine.Parse(["stash", "-m", "pop"]).Command.Name);
        Assert.Equal(["a.txt", "-b.txt", "--all"], Given(CommandLine.Parse(["stage", "a.txt", "--", "-b.txt", "--all"]), "paths"));
        Assert.Equal(["@@ -1 +1 @@", "@@ -9 +9 @@"], Given(CommandLine.Parse(["stage", "a.txt", "--hunk", "@@ -1 +1 @@", "--hunk", "@@ -9 +9 @@"]), "hunk"));
    }

    [Fact]
    public void A_message_that_looks_like_an_option_is_still_the_message() =>
        Assert.Equal(["--json"], Given(CommandLine.Parse(["commit", "-m", "--json"]), "message"));

    [Theory]
    [InlineData("There's no command \"dance\"", "dance")]
    [InlineData("mygit stack push", "stack")]
    [InlineData("has no --force-it", "push", "--force-it")]
    [InlineData("-m needs a value", "commit", "-m")]
    [InlineData("one too many", "switch", "main", "other")]
    public void What_it_doesnt_understand_is_explained(string expected, params string[] words) =>
        Assert.Contains(expected, Assert.Throws<CommandUsageException>(() => CommandLine.Parse(words)).Message);

    private static IReadOnlyList<string> Given(CommandLine line, string name) => line.Values.Single(entry => entry.Key.Name == name).Value;
}
