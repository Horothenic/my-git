using ModelContextProtocol.Client;
using MyGit.Core.Tests;
using static MyGit.Agents.Tests.AgentServerFixture;

namespace MyGit.Agents.Tests;

/// <summary>Going on with, and aborting, a merge or rebase that stopped on a conflict in a.txt.</summary>
public sealed class OperationToolsTests : IAsyncLifetime
{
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
    }

    // main and feature both changed a.txt; feature is checked out, and this command stops on the conflict.
    private async Task StopAsync(string command, bool answer = true)
    {
        _approver = new FakeApprover(answer);
        _fixture = await AgentServerFixture.StartAsync(AgentLevel.Local, _approver.Approver);
        var repository = _fixture.Repository;
        await repository.CommitFileAsync("a.txt", "one\n", "First");
        await repository.RunAsync("switch", "-c", "feature");
        await repository.CommitFileAsync("a.txt", "feature\n", "Feature work");
        await repository.RunAsync("switch", "main");
        await repository.CommitFileAsync("a.txt", "main\n", "Main work");
        await repository.RunAsync("switch", "feature");
        Assert.False((await repository.Git.RunAsync(repository.Path, [command, "main"])).Succeeded);
        _client = await _fixture.ConnectAsync();
    }

    private Task<string> OkAsync(string tool, string? key = null, object? value = null) => CallAsync(tool, isError: false, key, value);

    private Task<string> RefusedAsync(string tool, string? key = null, object? value = null) => CallAsync(tool, isError: true, key, value);

    private async Task<string> CallAsync(string tool, bool isError, string? key, object? value)
    {
        var arguments = new Dictionary<string, object?> { ["repository"] = _fixture.RepositoryName };
        if (key is not null)
        {
            arguments[key] = value;
        }

        var result = await AgentServerFixture.CallAsync(_client, tool, arguments);
        Assert.True((result.IsError ?? false) == isError, $"{tool}: {Text(result)}");
        return Text(result);
    }

    private async Task<string> GitAsync(params string[] arguments) => (await _fixture.Repository.RunAsync(arguments)).StandardOutput.Trim();

    private Task WriteAsync(string content) => File.WriteAllTextAsync(Path.Combine(_fixture.Repository.Path, "a.txt"), content);

    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task Continues_once_the_conflicts_are_resolved_and_staged(string command)
    {
        await StopAsync(command);

        Assert.Contains("Still in conflict: a.txt", await RefusedAsync("continue_operation"));

        await OkAsync("stage", "paths", new[] { "a.txt" }); // with the <<<<<<< lines still in it
        Assert.Contains("Conflict markers", await RefusedAsync("continue_operation"));

        await WriteAsync("both\n");
        await OkAsync("stage", "paths", new[] { "a.txt" });
        Assert.Equal($"Finished the {command}.", await OkAsync("continue_operation"));

        Assert.Equal("both", await GitAsync("show", "HEAD:a.txt"));
        Assert.Equal("feature", await GitAsync("branch", "--show-current"));
        Assert.Empty(_approver.Asked);
        Assert.Contains("Nothing stopped halfway", await RefusedAsync("continue_operation"));
    }

    [Fact]
    public async Task Aborting_asks_and_puts_everything_back()
    {
        await StopAsync("rebase");

        Assert.Equal("Aborted the rebase of feature.", await OkAsync("abort_operation"));

        Assert.Equal("abort the rebase of feature", Assert.Single(_approver.Asked).Action);
        Assert.Equal("feature", await GitAsync("show", "HEAD:a.txt"));
        Assert.Equal("", await GitAsync("status", "--porcelain"));
    }

    [Fact]
    public async Task A_denied_abort_changes_nothing()
    {
        await StopAsync("merge", answer: false);

        Assert.Contains("denied", await RefusedAsync("abort_operation"));

        Assert.StartsWith("UU a.txt", await GitAsync("status", "--porcelain"));
    }

    [Fact]
    public async Task Skipping_asks_and_leaves_the_commit_out_but_a_merge_has_none()
    {
        await StopAsync("rebase");

        await OkAsync("continue_operation", "skip", true);

        Assert.Equal(["Feature work"], Assert.Single(_approver.Asked).Lines);
        Assert.Equal("main", await GitAsync("show", "HEAD:a.txt"));

        await _fixture.DisposeAsync();
        await StopAsync("merge");
        Assert.Contains("no commit to leave out", await RefusedAsync("continue_operation", "skip", true));
    }
}
