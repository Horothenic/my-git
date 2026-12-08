using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using MyGit.Core.Repositories;
using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

/// <summary>
/// A running agent server (on a free port) over one throwaway repository, an agent store in the temp folder, and a
/// paired agent's token. <see cref="ConnectAsync"/> connects a real MCP client, as Claude Code or Cursor would.
/// </summary>
public sealed class AgentServerFixture : IAsyncDisposable
{
    private readonly string _storeFolder;
    private readonly List<McpClient> _clients = [];

    private AgentServerFixture(TempRepository repository, string storeFolder, AgentStore store, AgentServer server, string token, AgentActivityLog activity)
    {
        Activity = activity;
        Repository = repository;
        _storeFolder = storeFolder;
        Store = store;
        Server = server;
        Token = token;
    }

    public TempRepository Repository { get; }

    public AgentStore Store { get; }

    public AgentServer Server { get; }

    /// <summary>What the agents changed, as the app's activity log shows it.</summary>
    public AgentActivityLog Activity { get; }

    /// <summary>The token of the agent paired at the start (level Read unless asked otherwise).</summary>
    public string Token { get; }

    /// <summary>The repository's name in My Git (the temp folder's name).</summary>
    public string RepositoryName => System.IO.Path.GetFileName(Repository.Path);

    public static async Task<AgentServerFixture> StartAsync(
        AgentLevel level = AgentLevel.Read,
        IAgentApprover? approver = null,
        IAgentGitHub? gitHub = null,
        TimeSpan? approvalTimeout = null)
    {
        var repository = await TempRepository.CreateAsync();
        var storeFolder = TempRepository.CreateEmptyFolder();
        var store = new AgentStore(System.IO.Path.Combine(storeFolder, "agents.json"));
        var (_, token) = store.Pair("test agent", level);
        var repositories = new AgentRepositories(() => [RepositoryInfo.FromPath(repository.Path)]);
        var activity = new AgentActivityLog();
        var server = await AgentServer.StartAsync(0, repository.Git, store, repositories, activity, approver, gitHub, approvalTimeout);
        return new AgentServerFixture(repository, storeFolder, store, server, token, activity);
    }

    public async Task<McpClient> ConnectAsync(string? token = null)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(Server.Address),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token ?? Token}" },
        });
        var client = await McpClient.CreateAsync(transport);
        _clients.Add(client);
        return client;
    }

    /// <summary>Calls a tool on this fixture's repository and returns the result (an error result doesn't throw).</summary>
    public static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        await client.CallToolAsync(tool, arguments);

    public static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    public static JsonElement Json(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            await client.DisposeAsync();
        }

        await Server.DisposeAsync();
        Repository.Dispose();
        TempRepository.DeleteFolder(_storeFolder);
    }
}
