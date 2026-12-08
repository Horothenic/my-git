using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModelContextProtocol.Client;
using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

/// <summary>The config pasted into Claude Code and Cursor, and starting the server where it's meant to listen.</summary>
public sealed class AgentConfigTests
{
    [Fact]
    public async Task The_Cursor_config_connects_as_written()
    {
        await using var fixture = await AgentServerFixture.StartAsync();

        var config = JsonDocument.Parse(AgentConfig.Cursor(fixture.Server.Address, fixture.Token)).RootElement;
        var server = config.GetProperty("mcpServers").GetProperty("my-git");
        var headers = server.GetProperty("headers").EnumerateObject().ToDictionary(header => header.Name, header => header.Value.GetString()!);
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(server.GetProperty("url").GetString()!),
            AdditionalHeaders = headers,
        }));

        Assert.NotEmpty(await client.ListToolsAsync());
    }

    [Fact]
    public void The_Claude_Code_command_adds_an_http_server_with_the_token_for_every_project()
    {
        var command = AgentConfig.ClaudeCode("http://127.0.0.1:47100/mcp", "mga_abc");

        Assert.Equal(
            "claude mcp add --transport http --scope user my-git http://127.0.0.1:47100/mcp --header \"Authorization: Bearer mga_abc\"",
            command);
    }

    [Fact]
    public async Task Starting_on_a_port_thats_taken_fails_with_an_IO_error()
    {
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        using var repository = await TempRepository.CreateAsync();
        var folder = TempRepository.CreateEmptyFolder();
        try
        {
            var store = new AgentStore(Path.Combine(folder, "agents.json"));

            await Assert.ThrowsAnyAsync<IOException>(() =>
                AgentServer.StartAsync(port, repository.Git, store, new AgentRepositories(() => [])));
        }
        finally
        {
            TempRepository.DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task It_starts_on_the_port_asked_for()
    {
        // A free port, then released, so the server can take it.
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        using var repository = await TempRepository.CreateAsync();
        var folder = TempRepository.CreateEmptyFolder();
        try
        {
            await using var server = await AgentServer.StartAsync(
                port, repository.Git, new AgentStore(Path.Combine(folder, "agents.json")), new AgentRepositories(() => []));

            Assert.Equal($"http://127.0.0.1:{port}/mcp", server.Address);
        }
        finally
        {
            TempRepository.DeleteFolder(folder);
        }
    }
}
