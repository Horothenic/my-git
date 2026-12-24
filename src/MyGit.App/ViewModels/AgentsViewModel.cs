using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Agents;
using MyGit.Agents.Setup;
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

/// <summary>One paired agent in the Agents window.</summary>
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
    private Task RenameAsync() => _owner.RenameAsync(this);

    [RelayCommand]
    private Task RevokeAsync() => _owner.RevokeAsync(this);
}

/// <summary>
/// The Agents window: the steps to set agents up, the paired ones (change what they can do, revoke them), and Advanced
/// (the address, other agents, another computer).
/// </summary>
public sealed partial class AgentsViewModel : ObservableObject
{
    private readonly AgentHost _host;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly CommandSetup _command;
    private readonly string _home;
    private readonly bool _loading;

    public AgentsViewModel(AgentHost host, IDialogService dialogs, IShellService shell, CommandSetup command, string home)
    {
        _host = host;
        _command = command;
        _home = home;
        _dialogs = dialogs;
        _shell = shell;
        _loading = true;
        IsEnabled = host.IsRunning || host.Problem is not null;
        PortText = PortNow;
        _loading = false;
        Reload();
        host.AgentSeen += OnAgentSeen;
        host.PropertyChanged += OnHostChanged;
        host.Agents.Changed += OnAgentsChanged;
    }

    /// <summary>Raised when the window should close.</summary>
    public event Action? Finished;

    [ObservableProperty]
    public partial bool IsAdvancedShown { get; set; }

    [RelayCommand]
    private void Done() => Finished?.Invoke();

    /// <summary>"mygit" in a terminal: what's there now, and what the button does.</summary>
    public string CommandText => CommandProblem ?? (!_command.IsIncluded ? "This build doesn't include it"
        : _command.State() switch
        {
            SetupState.Ready when OperatingSystem.IsWindows() => "Installed. Terminals opened from now on have it.",
            SetupState.Ready => "Installed in ~/.local/bin (add that to your PATH if a terminal doesn't find it)",
            SetupState.Old => "Points to another copy of My Git",
            SetupState.SomeoneElses => $"{_command.Link} is something else",
            _ => "Agents use it to work through My Git",
        });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommandText))]
    public partial string? CommandProblem { get; private set; }

    public bool CanInstallCommand => _command.IsIncluded && _command.State() is SetupState.Missing or SetupState.Old;

    /// <summary>The skill that tells Claude Code when to use mygit.</summary>
    public string SkillText => SkillProblem ?? AgentInstructions.SkillState(_home) switch
    {
        SetupState.Ready => "Claude Code knows how to use it",
        SetupState.Old => "Claude Code has another version of the instructions",
        SetupState.SomeoneElses => "Claude Code has a my-git skill that isn't from My Git",
        _ => "Tells Claude Code when to use mygit, in every project",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkillText))]
    public partial string? SkillProblem { get; private set; }

    public bool CanInstallSkill => AgentInstructions.SkillState(_home) is SetupState.Missing or SetupState.Old;

    [RelayCommand]
    private async Task InstallCommandAsync()
    {
        CommandProblem = await TryAsync(_command.Install);
        OnPropertyChanged(nameof(CommandText));
        OnPropertyChanged(nameof(CanInstallCommand));
    }

    [RelayCommand]
    private async Task InstallSkillAsync()
    {
        SkillProblem = await TryAsync(() => AgentInstructions.InstallSkill(_home));
        OnPropertyChanged(nameof(SkillText));
        OnPropertyChanged(nameof(CanInstallSkill));
    }

    /// <summary>The same instructions, for AGENTS.md or another agent's rules.</summary>
    [RelayCommand]
    private Task CopyInstructionsAsync() => _shell.CopyTextAsync(AgentInstructions.Text);

    /// <summary>For Claude Code's settings.json: no commits or pushes with git directly.</summary>
    [RelayCommand]
    private Task CopyRulesAsync() => _shell.CopyTextAsync(AgentInstructions.ClaudeCodeRules);

    // Telling Windows about the new PATH can take a second: not on the UI thread. Returns what went wrong.
    private static async Task<string?> TryAsync(Action install)
    {
        try
        {
            await Task.Run(install);
            return null;
        }
        catch (Exception exception) when (exception is SetupException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return exception.Message;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsEnabled { get; set; }

    public string Address => _host.Address;

    /// <summary>The port in the address, as typed; it changes when the box loses the focus.</summary>
    [ObservableProperty]
    public partial string? PortText { get; set; }

    private string PortNow => _host.Port.ToString(CultureInfo.InvariantCulture);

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

    // Ports below 1024 belong to the system. Anything that isn't a port goes back to the one in use.
    partial void OnPortTextChanged(string? value)
    {
        if (_loading || value == PortNow)
        {
            return;
        }

        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1024 and <= 65535 && port != _host.Port)
        {
            _ = SetPortAsync(port);
        }
        else
        {
            // Not from inside the change: the box is still handing over what was typed.
            Dispatcher.UIThread.Post(() => PortText = PortNow);
        }
    }

    private async Task SetPortAsync(int port)
    {
        await _host.SetPortAsync(port);
        OnPropertyChanged(nameof(Address));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasProblem));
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
        await _dialogs.ShowPairAgentAsync(new PairAgentViewModel(_host.Agents, _host.Port, _shell));
        Reload();
    }

    internal void SetLevel(PairedAgentRowViewModel row, AgentLevel level) => _host.Agents.SetLevel(row.Agent.Id, level);

    internal async Task RenameAsync(PairedAgentRowViewModel row)
    {
        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            $"Rename {row.Name}",
            "Only the name changes: it keeps its token and what it can do.",
            row.Name,
            "Rename",
            name => Task.FromResult(string.IsNullOrWhiteSpace(name) ? "Type a name." : null)));
        if (answer is not null)
        {
            _host.Agents.Rename(row.Agent.Id, answer.Name);
            Reload();
        }
    }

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

    // Paired from a terminal while the window is open. A changed level is already in its row.
    private void OnAgentsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_host.Agents.Agents.Select(agent => agent.Id).SequenceEqual(Agents.Select(row => row.Agent.Id)))
        {
            Reload();
        }
    });

    /// <summary>The window closed: stop listening to the host.</summary>
    public void Detach()
    {
        _host.AgentSeen -= OnAgentSeen;
        _host.PropertyChanged -= OnHostChanged;
        _host.Agents.Changed -= OnAgentsChanged;
    }
}
