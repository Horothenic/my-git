using System.Net;
using System.Net.Sockets;
using MyGit.Cli;
using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

/// <summary>The mygit program against a running My Git: how it finds it, who it says it is, and what it prints.</summary>
public sealed class CliTests : IDisposable
{
    private readonly string _data = TempRepository.CreateEmptyFolder();
    private readonly Dictionary<string, string> _environment = [];

    public void Dispose() => TempRepository.DeleteFolder(_data);

    private async Task<(int Exit, string Output, string Error)> RunAsync(string folder, string piped, params string[] arguments)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var exit = await new CommandLineClient(new Connection(_data, name => _environment.GetValueOrDefault(name)), new StringReader(piped), output, error)
            .RunAsync(arguments, folder);
        return (exit, output.ToString(), error.ToString());
    }

    private void Paired(AgentServerFixture fixture, string agent = "Terminal")
    {
        File.WriteAllText(Path.Combine(_data, "settings.json"), $$"""{ "Theme": "Dark", "AgentsPort": {{fixture.Server.Port}} }""");
        File.WriteAllText(Path.Combine(_data, "agent-tokens.json"), $$"""{ "{{agent}}": "{{fixture.Token}}" }""");
    }

    [Fact]
    public async Task It_finds_My_Git_through_its_settings_and_prints_the_answer()
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        Paired(fixture);

        Assert.Equal((0, "On main, not on GitHub yet\nNo changes\n", string.Empty), await RunAsync(fixture.Repository.Path, string.Empty, "status"));

        var (exit, output, error) = await RunAsync(fixture.Repository.Path, string.Empty, "commit", "-m", "No");
        Assert.Equal((1, string.Empty), (exit, output));
        Assert.Contains("can only read", error);
    }

    [Fact]
    public async Task A_dash_is_whats_piped_in()
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Local);
        await fixture.Repository.CommitFileAsync("a.txt", "one\n", "First");
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository.Path, "a.txt"), "two\n");
        Paired(fixture);

        await RunAsync(fixture.Repository.Path, string.Empty, "stage", "--all");
        var (exit, _, error) = await RunAsync(fixture.Repository.Path, "Título “con” acentos\n\nWhy it changed.\n", "commit", "-m", "-");

        Assert.True(exit == 0, error);
        Assert.Equal("Título “con” acentos\n\nWhy it changed.", (await fixture.Repository.RunAsync("log", "-1", "--format=%B")).StandardOutput.Trim().ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Each_agent_uses_its_own_token()
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        Paired(fixture, "Claude Code");

        Assert.Equal(CommandLineClient.NoConnection, (await RunAsync(_data, string.Empty, "repos")).Exit); // your own terminal isn't paired
        _environment["CLAUDECODE"] = "1";
        Assert.Equal(0, (await RunAsync(_data, string.Empty, "repos")).Exit);
        _environment["MYGIT_AGENT"] = "Another";
        Assert.Contains("isn't paired", (await RunAsync(_data, string.Empty, "repos")).Error);
        _environment["MYGIT_TOKEN"] = fixture.Token;
        Assert.Equal(0, (await RunAsync(_data, string.Empty, "repos")).Exit);
    }

    [Fact]
    public async Task When_My_Git_is_closed_or_revoked_the_agent_it_says_so()
    {
        int free;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            free = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        _environment["MYGIT_TOKEN"] = "mga_x";
        _environment["MYGIT_ADDRESS"] = $"http://127.0.0.1:{free}/";
        var closed = await RunAsync(_data, string.Empty, "repos");
        Assert.Equal(CommandLineClient.NoConnection, closed.Exit);
        Assert.Contains("Open it", closed.Error);

        await using var fixture = await AgentServerFixture.StartAsync();
        _environment["MYGIT_ADDRESS"] = $"http://127.0.0.1:{fixture.Server.Port}";
        var unknown = await RunAsync(_data, string.Empty, "repos");
        Assert.Equal(CommandLineClient.NoConnection, unknown.Exit);
        Assert.Contains("doesn't know this token", unknown.Error);
    }
}
