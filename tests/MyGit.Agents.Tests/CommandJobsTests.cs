using MyGit.Agents.Commands;
using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

/// <summary>A push to main waits for the user, longer than the command that asked for it.</summary>
public sealed class CommandJobsTests : IAsyncLifetime
{
    private readonly string _remote = TempRepository.CreateEmptyFolder();
    private readonly TaskCompletionSource _answered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private FakeApprover _approver = null!;
    private AgentServerFixture _fixture = null!;

    public async Task InitializeAsync()
    {
        // The card is up until the test answers; then it's Allow.
        _approver = new FakeApprover(answer: true) { WhileAsking = () => _answered.Task };
        _fixture = await AgentServerFixture.StartAsync(AgentLevel.Outward, _approver.Approver);
        var repository = _fixture.Repository;
        await repository.CommitFileAsync("a.txt", "one\n", "First");
        await repository.Git.RunCheckedAsync(_remote, ["init", "--bare", "-q", "-b", "main"]);
        await repository.RunAsync("remote", "add", "origin", _remote);
        await repository.RunAsync("push", "-q", "-u", "origin", "main");
        await repository.CommitFileAsync("b.txt", "b\n", "Straight to main");
    }

    public async Task DisposeAsync()
    {
        _answered.TrySetResult();
        await _fixture.DisposeAsync();
        TempRepository.DeleteFolder(_remote);
    }

    private async Task<string> OnGitHubAsync() => (await _fixture.Repository.Git.RunCheckedAsync(_remote, ["log", "-1", "--format=%s", "main"])).StandardOutput.Trim();

    // Asks, and comes back while the card is up.
    private async Task<int> AskAsync()
    {
        var asked = await _fixture.RunAsync("push", "--wait", "2");
        Assert.Equal(CommandExit.Waiting, asked.ExitCode);
        Assert.Contains("Waiting for the user's OK in My Git to push to main", asked.Error);
        Assert.Contains($"mygit wait {asked.Waiting}", asked.Error);
        return asked.Waiting!.Value;
    }

    [Fact]
    public async Task It_goes_ahead_once_allowed_though_the_command_ended()
    {
        var number = await AskAsync();
        Assert.Equal(CommandExit.Waiting, (await _fixture.RunAsync("wait", $"{number}", "--wait", "0")).ExitCode);
        Assert.Equal("First", await OnGitHubAsync());

        _answered.SetResult();

        Assert.Equal(new CommandResponse(0, "Pushed 1 commit to origin/main.\n"), await _fixture.RunAsync("wait", $"{number}"));
        Assert.Equal("Straight to main", await OnGitHubAsync());
        Assert.Equal(0, (await _fixture.RunAsync("wait")).ExitCode); // the last one, asked again
    }

    [Fact]
    public async Task Asking_again_while_the_card_is_up_doesnt_make_another()
    {
        var number = await AskAsync();

        Assert.Equal(number, await AskAsync());
        Assert.Single(_approver.Asked);
    }

    [Fact]
    public async Task Taken_back_or_revoked_nothing_happens()
    {
        // This card is answered by nobody: it goes when it's taken away.
        await _fixture.DisposeAsync();
        _approver = new FakeApprover(answer: null);
        _fixture = await AgentServerFixture.StartAsync(AgentLevel.Outward, _approver.Approver);
        await _fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await _fixture.Repository.RunAsync("remote", "add", "origin", _remote);
        await _fixture.Repository.RunAsync("push", "-q", "-f", "-u", "origin", "main");
        await _fixture.Repository.CommitFileAsync("b.txt", "b\n", "Straight to main");

        var number = await AskAsync();
        Assert.Contains("nothing was done", (await _fixture.RunAsync("cancel", $"{number}")).Output);
        Assert.Contains("took it back", (await _fixture.RunAsync("wait", $"{number}")).Error);
        Assert.True(_approver.WasCancelled);
        Assert.Equal(CommandExit.Failed, (await _fixture.RunAsync("cancel", $"{number}")).ExitCode);

        await AskAsync();
        _fixture.Store.SetLevel(_fixture.Store.Agents.Single().Id, AgentLevel.Read);
        Assert.Contains("access changed", (await _fixture.RunAsync("wait")).Error);
        Assert.Equal("First", await OnGitHubAsync());
    }

    [Fact]
    public async Task Nothing_on_its_way_says_so()
    {
        Assert.Contains("Nothing is on its way", (await _fixture.RunAsync("wait")).Error);
        Assert.Contains("no command 99", (await _fixture.RunAsync("wait", "99")).Error);
        Assert.Equal(CommandExit.Usage, (await _fixture.RunAsync("wait", "soon")).ExitCode);
    }
}
