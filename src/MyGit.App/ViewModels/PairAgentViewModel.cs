using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Agents;
using MyGit.App.Services;

namespace MyGit.App.ViewModels;

/// <summary>
/// The Pair an agent card: a name and what it can do, then its token (shown once) and ready-to-paste config for
/// Claude Code and Cursor.
/// </summary>
public sealed partial class PairAgentViewModel : ObservableObject
{
    private readonly AgentStore _agents;
    private readonly string _address;
    private readonly IShellService _shell;

    public PairAgentViewModel(AgentStore agents, string address, IShellService shell)
    {
        _agents = agents;
        _address = address;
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
    [NotifyPropertyChangedFor(nameof(IsCreated), nameof(IsAsking), nameof(ClaudeCodeCommand), nameof(CursorConfig))]
    public partial string? Token { get; private set; }

    public bool IsCreated => Token is not null;

    public bool IsAsking => Token is null;

    /// <summary>For a terminal: adds My Git to Claude Code for every project.</summary>
    public string ClaudeCodeCommand => AgentConfig.ClaudeCode(_address, Token ?? string.Empty);

    /// <summary>For Cursor's mcp.json (~/.cursor/mcp.json for every project).</summary>
    public string CursorConfig => AgentConfig.Cursor(_address, Token ?? string.Empty);

    private bool CanCreate() => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private void Create() => Token = _agents.Pair(Name, Level.Level).Token;

    [RelayCommand]
    private Task CopyTokenAsync() => _shell.CopyTextAsync(Token ?? string.Empty);

    [RelayCommand]
    private Task CopyClaudeCodeAsync() => _shell.CopyTextAsync(ClaudeCodeCommand);

    [RelayCommand]
    private Task CopyCursorAsync() => _shell.CopyTextAsync(CursorConfig);

    [RelayCommand]
    private void Done() => Finished?.Invoke();
}
