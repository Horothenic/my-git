using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Agents;
using MyGit.App.Services;

namespace MyGit.App.ViewModels;

/// <summary>
/// The Pair by hand card: a name and what it can do, then its token (shown once) and how to give it to mygit. For an
/// agent on another computer; on this one "mygit pair" does it all.
/// </summary>
public sealed partial class PairAgentViewModel : ObservableObject
{
    private readonly AgentStore _agents;
    private readonly int _port;
    private readonly IShellService _shell;

    public PairAgentViewModel(AgentStore agents, int port, IShellService shell)
    {
        _agents = agents;
        _port = port;
        _shell = shell;
    }

    /// <summary>Raised when the card should close.</summary>
    public event Action? Finished;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string Name { get; set; } = string.Empty;

    public IReadOnlyList<AgentLevelOption> Levels => AgentLevelOption.All;

    [ObservableProperty]
    public partial AgentLevelOption Level { get; set; } = AgentLevelOption.For(AgentLevel.Read);

    /// <summary>The new agent's token, once created (only shown here; My Git keeps just its hash).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCreated), nameof(IsAsking), nameof(Variable))]
    public partial string? Token { get; private set; }

    public bool IsCreated => Token is not null;

    public bool IsAsking => Token is null;

    /// <summary>What mygit reads the token from.</summary>
    public string Variable => $"MYGIT_TOKEN={Token}";

    /// <summary>Run on this computer: the other one then reaches My Git as if it were there.</summary>
    public string Tunnel => $"ssh -R {_port}:127.0.0.1:{_port} user@the-other-computer";

    private bool CanCreate() => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private void Create() => Token = _agents.Pair(Name, Level.Level).Token;

    [RelayCommand]
    private Task CopyVariableAsync() => _shell.CopyTextAsync(Variable);

    [RelayCommand]
    private Task CopyTunnelAsync() => _shell.CopyTextAsync(Tunnel);

    [RelayCommand]
    private void Done() => Finished?.Invoke();
}
