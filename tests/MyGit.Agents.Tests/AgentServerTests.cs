using System.Net;
using System.Net.Sockets;
using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

/// <summary>Starting the server where it's meant to listen.</summary>
public sealed class AgentServerTests
{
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

            Assert.Equal($"http://127.0.0.1:{port}", server.Address);
        }
        finally
        {
            TempRepository.DeleteFolder(folder);
        }
    }
}
