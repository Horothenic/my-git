using System.Net.Sockets;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MyGit.Agents;
using MyGit.Agents.Setup;
using MyGit.Core.Git;
using MyGit.Core.Repositories;
using MyGit.Core.Settings;

namespace MyGit.App.Services;

/// <summary>
/// Runs the agent server while Settings > Agents is on (from startup, if it was on when My Git closed), and stops it
/// when it's turned off or the app closes. Its properties change on the UI thread.
/// </summary>
public sealed partial class AgentHost : ObservableObject
{
    private readonly IGitRunner _git;
    private readonly AppSettingsStore _settings;
    private readonly RepositoryStore _repositories;
    private AgentServer? _server;

    public AgentHost(IGitRunner git, AppSettingsStore settings, RepositoryStore repositories, AgentStore agents)
    {
        _git = git;
        _settings = settings;
        _repositories = repositories;
        Agents = agents;
    }

    public AgentStore Agents { get; }

    /// <summary>What agents changed (kept while the server stops and starts again, and saved for the next time).</summary>
    public AgentActivityLog Activity { get; } = new(AgentActivityLog.DefaultFilePath);

    /// <summary>Shows the approval cards (set before the server starts).</summary>
    public IAgentApprover? Approver { get; set; }

    /// <summary>Shows the card of an agent that asks to be paired (set before the server starts).</summary>
    public IAgentPairer? Pairer { get; set; }

    /// <summary>GitHub through the signed-in account (set before the server starts).</summary>
    public IAgentGitHub? GitHub { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    /// <summary>Why it isn't running though it's on (e.g. the port is taken), or null.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    public int Port => _settings.Settings.AgentsPort;

    public string Address => $"http://127.0.0.1:{Port}";

    /// <summary>When each agent (by id) last made a call, since My Git started.</summary>
    public Dictionary<string, DateTimeOffset> LastSeen { get; } = [];

    /// <summary>An agent made a call (on the UI thread).</summary>
    public event Action<PairedAgent>? AgentSeen;

    /// <summary>At startup: starts it if it was left on.</summary>
    public Task StartIfEnabledAsync() => _settings.Settings.AgentsEnabled ? StartAsync() : Task.CompletedTask;

    public async Task SetEnabledAsync(bool enabled)
    {
        _settings.Settings.AgentsEnabled = enabled;
        _settings.Save();
        if (enabled)
        {
            await StartAsync();
        }
        else
        {
            await StopAsync();
        }
    }

    /// <summary>Listens on another port from now on. mygit reads the port from the settings, so agents on this computer keep working.</summary>
    public async Task SetPortAsync(int port)
    {
        _settings.Settings.AgentsPort = port;
        _settings.Save();
        if (_settings.Settings.AgentsEnabled)
        {
            await StopAsync();
            await StartAsync();
        }
    }

    public async Task StopAsync()
    {
        if (_server is { } server)
        {
            _server = null;
            await server.DisposeAsync();
        }

        IsRunning = false;
        Problem = null;
    }

    /// <summary>My Git is closing: stops the server without waiting on the UI thread (which is blocked here).</summary>
    public void StopForExit()
    {
        if (_server is { } server)
        {
            _server = null;
            Task.Run(async () => await server.DisposeAsync()).Wait(TimeSpan.FromSeconds(2));
        }
    }

    private async Task StartAsync()
    {
        if (_server is not null)
        {
            return;
        }

        try
        {
            // The repository list lives on the UI thread; a tool call asks it for a copy.
            var repositories = new AgentRepositories(() => Dispatcher.UIThread.CheckAccess()
                ? [.. _repositories.Repositories]
                : Dispatcher.UIThread.Invoke(() => (IReadOnlyList<RepositoryInfo>)[.. _repositories.Repositories]));
            _server = await AgentServer.StartAsync(Port, _git, Agents, repositories, Activity, Approver, GitHub, pairer: Pairer);
            _server.AgentSeen += agent => Dispatcher.UIThread.Post(() =>
            {
                LastSeen[agent.Id] = DateTimeOffset.Now;
                AgentSeen?.Invoke(agent);
            });
            IsRunning = true;
            Problem = null;
        }
        catch (Exception exception) when (exception is IOException or SocketException || exception.InnerException is SocketException)
        {
            _server = null;
            IsRunning = false;
            Problem = $"Port {Port} is in use by another program, so agents can't connect. Change it below.";
        }
    }
}
