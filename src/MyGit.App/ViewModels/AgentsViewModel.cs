using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Agents;
using MyGit.App.Services;

namespace MyGit.App.ViewModels;

/// <summary>A level in the "Can" dropdowns.</summary>
public sealed record AgentLevelOption(AgentLevel Level, string Name)
{
    public static IReadOnlyList<AgentLevelOption> All { get; } =
    [
        new(AgentLevel.Read, "Read only"),
        new(AgentLevel.Local, "Read and local changes"),
        new(AgentLevel.Outward, "Everything (asks before critical GitHub changes)"),
    ];

    public static AgentLevelOption For(AgentLevel level) => All.First(option => option.Level == level);

    public override string ToString() => Name;
}

/// <summary>One paired agent in Settings > Agents.</summary>
public sealed partial class PairedAgentRowViewModel : ObservableObject
{
    private readonly AgentsViewModel _owner;
    private readonly bool _loading;

    public PairedAgentRowViewModel(AgentsViewModel owner, PairedAgent agent, DateTimeOffset? lastSeen)
    {
        _owner = owner;
        Agent = agent;
        _loading = true;
        Level = AgentLevelOption.For(agent.Level);
        _loading = false;
        LastSeen = lastSeen;
    }

    public PairedAgent Agent { get; }

    public string Name => Agent.Name;

    public IReadOnlyList<AgentLevelOption> Levels => AgentLevelOption.All;

    [ObservableProperty]
    public partial AgentLevelOption Level { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(SeenText))]
    public partial DateTimeOffset? LastSeen { get; set; }

    /// <summary>Made a call in the last few minutes (the green dot).</summary>
    public bool IsConnected => LastSeen is { } seen && DateTimeOffset.Now - seen < TimeSpan.FromMinutes(5);

    public string SeenText => LastSeen is { } seen ? $"Last call at {seen:t}" : "No calls since My Git started";

    partial void OnLevelChanged(AgentLevelOption value)
    {
        if (!_loading)
        {
            _owner.SetLevel(this, value.Level);
        }
    }

    [RelayCommand]
    private Task RevokeAsync() => _owner.RevokeAsync(this);
}

/// <summary>
/// Settings > Agents: turn the server on or off, see the address, pair agents, change what they can do, revoke them.
/// </summary>
public sealed partial class AgentsViewModel : ObservableObject
{
    private readonly AgentHost _host;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly bool _loading;

    public AgentsViewModel(AgentHost host, IDialogService dialogs, IShellService shell)
    {
        _host = host;
        _dialogs = dialogs;
        _shell = shell;
        _loading = true;
        IsEnabled = host.IsRunning || host.Problem is not null;
        _loading = false;
        Reload();
        host.AgentSeen += OnAgentSeen;
        host.PropertyChanged += OnHostChanged;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsEnabled { get; set; }

    public string Address => _host.Address;

    public string StatusText => _host.Problem
        ?? (IsEnabled ? "On while My Git is open" : "Off: no agent can connect");

    public bool HasProblem => _host.Problem is not null;

    public ObservableCollection<PairedAgentRowViewModel> Agents { get; } = [];

    public bool HasAgents => Agents.Count > 0;

    partial void OnIsEnabledChanged(bool value)
    {
        if (!_loading)
        {
            _ = ToggleAsync(value);
        }
    }

    private async Task ToggleAsync(bool enabled)
    {
        await _host.SetEnabledAsync(enabled);
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasProblem));
    }

    [RelayCommand]
    private Task CopyAddressAsync() => _shell.CopyTextAsync(Address);

    [RelayCommand]
    private async Task PairAsync()
    {
        await _dialogs.ShowPairAgentAsync(new PairAgentViewModel(_host.Agents, Address, _shell));
        Reload();
    }

    internal void SetLevel(PairedAgentRowViewModel row, AgentLevel level) => _host.Agents.SetLevel(row.Agent.Id, level);

    internal async Task RevokeAsync(PairedAgentRowViewModel row)
    {
        if (await _dialogs.ConfirmAsync(
                $"Revoke {row.Name}?",
                "Its token stops working right away. To use it again, pair it again and give it the new token.",
                "Revoke"))
        {
            _host.Agents.Revoke(row.Agent.Id);
            Reload();
        }
    }

    private void Reload()
    {
        Agents.Clear();
        foreach (var agent in _host.Agents.Agents)
        {
            Agents.Add(new PairedAgentRowViewModel(this, agent, _host.LastSeen.TryGetValue(agent.Id, out var seen) ? seen : null));
        }

        OnPropertyChanged(nameof(HasAgents));
    }

    private void OnAgentSeen(PairedAgent agent)
    {
        if (Agents.FirstOrDefault(row => row.Agent.Id == agent.Id) is { } row)
        {
            row.LastSeen = _host.LastSeen[agent.Id];
        }
    }

    private void OnHostChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasProblem));
    }

    /// <summary>Settings closed: stop listening to the host.</summary>
    public void Detach()
    {
        _host.AgentSeen -= OnAgentSeen;
        _host.PropertyChanged -= OnHostChanged;
    }
}
