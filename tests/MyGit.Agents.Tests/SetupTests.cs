using System.Net;
using System.Text;
using MyGit.Agents.Commands;
using MyGit.Agents.Setup;
using MyGit.Cli;
using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

/// <summary>"mygit pair", the mygit link, and the instructions My Git installs.</summary>
public sealed class SetupTests : IDisposable
{
    private readonly string _folder = TempRepository.CreateEmptyFolder();

    public void Dispose() => TempRepository.DeleteFolder(_folder);

    private sealed class FakePairer(Func<PairingRequest, CancellationToken, Task<AgentLevel?>> answer) : IAgentPairer
    {
        public List<PairingRequest> Asked { get; } = [];

        public Task<AgentLevel?> AskAsync(PairingRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return answer(request, cancellationToken);
        }
    }

    private async Task<(int Exit, string Output, string Error)> RunAsync(params string[] arguments)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var exit = await new CommandLineClient(new Connection(_folder, name => name == "CLAUDECODE" ? "1" : null), TextReader.Null, output, error).RunAsync(arguments, _folder);
        return (exit, output.ToString(), error.ToString());
    }

    private void SavePort(AgentServerFixture fixture) =>
        File.WriteAllText(Path.Combine(_folder, "settings.json"), $$"""{ "AgentsPort": {{fixture.Server.Port}} }""");

    [Fact]
    public async Task Pairing_gives_the_agent_the_access_chosen_on_the_card()
    {
        var pairer = new FakePairer((_, _) => Task.FromResult<AgentLevel?>(AgentLevel.Local));
        await using var fixture = await AgentServerFixture.StartAsync(pairer: pairer);
        SavePort(fixture);
        Assert.Equal(CommandLineClient.NoConnection, (await RunAsync("repos")).Exit);

        var (exit, output, error) = await RunAsync("pair");

        Assert.Equal(0, exit);
        Assert.Contains("Paired as Claude Code", output);
        var asked = Assert.Single(pairer.Asked);
        Assert.Equal("Claude Code", asked.Name);
        Assert.Contains(asked.Code, error); // the same code on both sides
        Assert.Equal(("Claude Code", AgentLevel.Local), fixture.Store.Agents.Select(agent => (agent.Name, agent.Level)).Last());
        Assert.Equal(0, (await RunAsync("repos")).Exit);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_folder, "agent-tokens.json")));
        }
    }

    [Fact]
    public async Task A_no_pairs_nobody()
    {
        await using var fixture = await AgentServerFixture.StartAsync(pairer: new FakePairer((_, _) => Task.FromResult<AgentLevel?>(null)));
        SavePort(fixture);

        var (exit, _, error) = await RunAsync("pair", "--name", "Something else");

        Assert.Equal(1, exit);
        Assert.Contains("said no", error);
        Assert.Single(fixture.Store.Agents); // only the fixture's own
        Assert.False(File.Exists(Path.Combine(_folder, "agent-tokens.json")));
    }

    [Fact]
    public async Task Stopping_the_command_takes_the_card_away_and_only_one_asks_at_a_time()
    {
        var up = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await AgentServerFixture.StartAsync(pairer: new FakePairer(async (_, cancelled) =>
        {
            up.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancelled);
            }
            finally
            {
                gone.TrySetResult();
            }

            return AgentLevel.Outward;
        }));
        using var stop = new CancellationTokenSource();
        using var http = new HttpClient();
        var first = http.SendAsync(PairRequest(fixture), stop.Token);
        await up.Task.WaitAsync(TimeSpan.FromSeconds(20));

        using var second = await http.SendAsync(PairRequest(fixture));
        Assert.Contains("Another agent is waiting", await second.Content.ReadAsStringAsync());

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await gone.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(fixture.Store.Agents);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Origin", "https://example.com")]
    [InlineData("Host", "example.com")]
    public async Task A_web_page_cant_ask_to_be_paired(string? header, string? value)
    {
        var pairer = new FakePairer((_, _) => Task.FromResult<AgentLevel?>(AgentLevel.Outward));
        await using var fixture = await AgentServerFixture.StartAsync(pairer: pairer);
        using var http = new HttpClient();
        using var request = PairRequest(fixture);
        if (header is null)
        {
            request.Headers.Remove(AgentServer.PairHeader);
        }
        else
        {
            request.Headers.TryAddWithoutValidation(header, value);
        }

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(pairer.Asked);
    }

    private static HttpRequestMessage PairRequest(AgentServerFixture fixture) =>
        new(HttpMethod.Post, $"http://127.0.0.1:{fixture.Server.Port}{AgentServer.PairRoute}")
        {
            Headers = { { AgentServer.PairHeader, "1" } },
            Content = new StringContent("""{"name":"Agent","code":"1234"}""", Encoding.UTF8, "application/json"),
        };

    [Fact]
    public void The_link_points_to_the_apps_own_command_and_leaves_others_alone()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // there it goes on the PATH, which is the real one
        }

        CommandSetup App(string name)
        {
            var setup = new CommandSetup(Path.Combine(_folder, name, "Contents", "MacOS"), _folder);
            Directory.CreateDirectory(setup.ProgramFolder);
            File.WriteAllText(setup.Program, "#!/bin/sh\n");
            return setup;
        }

        var app = App("My Git.app");
        Assert.Equal(SetupState.Missing, app.State());
        app.Install();
        Assert.Equal((SetupState.Ready, app.Program), (app.State(), new FileInfo(app.Link).LinkTarget));

        var moved = App("Moved.app");
        Assert.Equal(SetupState.Old, moved.State());
        moved.Install();
        Assert.Equal(SetupState.Ready, moved.State());

        File.Delete(app.Link);
        File.WriteAllText(app.Link, "someone else's");
        Assert.Throws<SetupException>(app.Install);
        Assert.Equal("someone else's", File.ReadAllText(app.Link));
    }

    [Fact]
    public void The_skill_is_updated_but_someone_elses_is_kept()
    {
        var file = AgentInstructions.SkillFile(_folder);
        AgentInstructions.InstallSkill(_folder);
        Assert.Equal(SetupState.Ready, AgentInstructions.SkillState(_folder));
        Assert.StartsWith("---\nname: my-git\n", File.ReadAllText(file));

        File.AppendAllText(file, "older\n");
        Assert.Equal(SetupState.Old, AgentInstructions.SkillState(_folder));
        AgentInstructions.InstallSkill(_folder);
        Assert.Equal(SetupState.Ready, AgentInstructions.SkillState(_folder));

        File.WriteAllText(file, "mine");
        Assert.Throws<SetupException>(() => AgentInstructions.InstallSkill(_folder));
        Assert.Equal("mine", File.ReadAllText(file));
    }

    [Fact]
    public void The_skill_from_1_10_0_is_still_My_Gits_own()
    {
        AgentInstructions.InstallSkill(_folder);
        var file = AgentInstructions.SkillFile(_folder);
        var released = File.ReadAllText(file).Replace("(Agents window)", "(Settings > Agents)", StringComparison.Ordinal);
        File.WriteAllText(file, released);

        Assert.Contains("<!-- Written by My Git (Settings > Agents). Updating it there replaces changes made here. -->", released);
        Assert.Equal(SetupState.Old, AgentInstructions.SkillState(_folder));
        AgentInstructions.InstallSkill(_folder);
        Assert.Equal(SetupState.Ready, AgentInstructions.SkillState(_folder));
    }

    // The instructions are written by hand: the commands in them have to exist.
    [Fact]
    public void Every_command_in_the_instructions_is_real()
    {
        var lines = AgentInstructions.Text.Split('\n').Where(line => line.StartsWith("    mygit ", StringComparison.Ordinal)).ToList();

        Assert.True(lines.Count >= 9);
        Assert.All(lines, line => Assert.NotNull(AgentCommand.Find(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..])));
    }
}
