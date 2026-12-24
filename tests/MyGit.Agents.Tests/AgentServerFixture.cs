using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MyGit.Agents.Commands;
using MyGit.Agents.Setup;
using MyGit.Core.Repositories;
using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

/// <summary>
/// A running agent server (on a free port) over one throwaway repository, an agent store in the temp folder, and a
/// paired agent's token. Everything goes through real command lines, as the mygit program sends them.
/// </summary>
public sealed class AgentServerFixture : IAsyncDisposable
{
    private readonly string _storeFolder;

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
        TimeSpan? approvalTimeout = null,
        IAgentPairer? pairer = null)
    {
        var repository = await TempRepository.CreateAsync();
        var storeFolder = TempRepository.CreateEmptyFolder();
        var store = new AgentStore(System.IO.Path.Combine(storeFolder, "agents.json"));
        var (_, token) = store.Pair("test agent", level);
        var repositories = new AgentRepositories(() => [RepositoryInfo.FromPath(repository.Path)]);
        var activity = new AgentActivityLog();
        var server = await AgentServer.StartAsync(0, repository.Git, store, repositories, activity, approver, gitHub, approvalTimeout, pairer);
        return new AgentServerFixture(repository, storeFolder, store, server, token, activity);
    }

    /// <summary>What the mygit command does: sends the words typed after it, from the repository's folder.</summary>
    public Task<CommandResponse> RunAsync(params string[] arguments) => RunInAsync(Repository.Path, arguments);

    /// <summary><see cref="RunAsync"/> from another folder.</summary>
    public async Task<CommandResponse> RunInAsync(string folder, params string[] arguments)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{Server.Port}{AgentServer.CommandRoute}")
        {
            Content = JsonContent.Create(new CommandRequest(arguments, folder)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await http.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CommandResponse>())!;
    }

    /// <summary>
    /// Runs the command behind an action (its name in the activity list, "create_branch") with its method's parameters,
    /// written out as a command line: mygit branch create --repo … --json --from main -- new-branch.
    /// </summary>
    public Task<CommandResponse> CallAsync(string action, Dictionary<string, object?> parameters)
    {
        var command = AgentCommand.All.Single(item => item.Method.Equals(action.Replace("_", string.Empty), StringComparison.OrdinalIgnoreCase));
        List<string> words = [.. command.Name.Split(' '), "--json"];
        List<string> places = [];
        foreach (var (name, value) in parameters)
        {
            if (name == "repository")
            {
                words.AddRange(["--repo", (string)value!]);
            }
            else if (command.Arguments.Any(argument => argument.Info.Name == name))
            {
                places.AddRange(value as string[] ?? [$"{value}"]);
            }
            else
            {
                var option = command.Options.Single(option => option.Info.Name == name);
                words.AddRange(value switch
                {
                    bool on => on == option.TurnsOff ? [] : [$"--{option.Name}"],
                    string[] several => several.SelectMany(one => new[] { $"--{option.Name}", one }),
                    _ => [$"--{option.Name}", $"{value}"],
                });
            }
        }

        return RunAsync([.. words, "--", .. places]);
    }

    /// <summary>What it said: the error, or the result (as compact JSON when it's data).</summary>
    public static string Text(CommandResponse response)
    {
        if (response.ExitCode != CommandExit.Done)
        {
            return response.Error;
        }

        var result = JsonDocument.Parse(response.Output).RootElement;
        return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("result", out var said) ? said.GetString()! : JsonSerializer.Serialize(result);
    }

    public static JsonElement Json(CommandResponse response)
    {
        Assert.True(response.ExitCode == CommandExit.Done, response.Error);
        return JsonDocument.Parse(response.Output).RootElement;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        Repository.Dispose();
        TempRepository.DeleteFolder(_storeFolder);
    }
}
