using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Agents;
using MyGit.Agents.Setup;

namespace MyGit.App.ViewModels;

/// <summary>A line on the card: "+ 3a1f2c9 Fix login" goes up (green), "− 9d2abe6 Old" is replaced (red).</summary>
public sealed record ApprovalLine(string Text)
{
    public bool IsAdded => Text.StartsWith("+ ", StringComparison.Ordinal);

    public bool IsRemoved => Text.StartsWith("− ", StringComparison.Ordinal);

    public bool IsPlain => !IsAdded && !IsRemoved;
}

/// <summary>One "Claude Code wants to force push fix-login" card, until Allow, Deny, or the time is up.</summary>
public sealed partial class ApprovalCardViewModel : ObservableObject
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action<ApprovalCardViewModel> _close;

    public ApprovalCardViewModel(ApprovalRequest request, Action<ApprovalCardViewModel> close)
    {
        Request = request;
        _close = close;
        Lines = [.. request.Lines.Select(line => new ApprovalLine(line))];
        Tick();
    }

    public ApprovalRequest Request { get; }

    public string Title => $"{Request.Agent.Name} wants to {Request.Action}";

    public string Where => Request.Where;

    public IReadOnlyList<ApprovalLine> Lines { get; }

    public bool HasLines => Lines.Count > 0;

    public string? Warning => Request.Warning;

    public bool HasWarning => Request.Warning is not null;

    public string ConfirmLabel => Request.ConfirmLabel;

    /// <summary>A force push or a deletion on GitHub: a red card and button.</summary>
    public bool IsDanger => Request.IsDanger;

    public bool IsNotDanger => !Request.IsDanger;

    /// <summary>"Denied in 1:52 if you don't answer".</summary>
    [ObservableProperty]
    public partial string CountdownText { get; private set; } = string.Empty;

    internal Task<bool> Answer => _answer.Task;

    internal void Tick()
    {
        var left = Request.Deadline - DateTimeOffset.Now;
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        CountdownText = $"Denied in {(int)left.TotalMinutes}:{left.Seconds:00} if you don't answer";
    }

    /// <summary>The agent hung up or the time ran out: the card goes, and the agent hears no.</summary>
    internal void Cancel() => _answer.TrySetCanceled();

    [RelayCommand]
    private void Allow() => Respond(true);

    [RelayCommand]
    private void Deny() => Respond(false);

    private void Respond(bool allowed)
    {
        _answer.TrySetResult(allowed);
        _close(this);
    }
}

/// <summary>The "Claude Code wants to be paired" card: what it can do is chosen here, and starts at reading only.</summary>
public sealed partial class PairingCardViewModel(PairingRequest request, Action<PairingCardViewModel> close) : ObservableObject
{
    private readonly TaskCompletionSource<AgentLevel?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Title => $"{request.Name} wants to be paired";

    /// <summary>Also in the terminal that asked.</summary>
    public string Code => request.Code;

    public IReadOnlyList<AgentLevelOption> Levels => AgentLevelOption.All;

    [ObservableProperty]
    public partial AgentLevelOption Level { get; set; } = AgentLevelOption.For(AgentLevel.Read);

    internal Task<AgentLevel?> Answer => _answer.Task;

    /// <summary>The command was stopped or the time ran out.</summary>
    internal void Cancel() => _answer.TrySetCanceled();

    [RelayCommand]
    private void Allow() => Respond(Level.Level);

    [RelayCommand]
    private void Deny() => Respond(null);

    private void Respond(AgentLevel? level)
    {
        _answer.TrySetResult(level);
        close(this);
    }
}

/// <summary>
/// The approval cards over the window: one per critical change an agent asks for (force push, push to main, push a
/// stack, merge, delete on GitHub), oldest on top. The agent's call waits for the answer. Above them, an agent that asks
/// to be paired.
/// </summary>
public sealed partial class AgentApprovalsViewModel : ObservableObject, IAgentApprover, IAgentPairer
{
    private readonly DispatcherTimer _timer;

    public AgentApprovalsViewModel()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            foreach (var card in Cards)
            {
                card.Tick();
            }
        };
    }

    public ObservableCollection<ApprovalCardViewModel> Cards { get; } = [];

    /// <summary>One at most (see <see cref="AgentPairings"/>).</summary>
    public ObservableCollection<PairingCardViewModel> Pairings { get; } = [];

    public bool HasCards => Cards.Count > 0 || Pairings.Count > 0;

    /// <summary>A card came up (the window asks for attention if it's in the background).</summary>
    public event Action? CardShown;

    public async Task<bool> AskAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        var card = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var added = new ApprovalCardViewModel(request, Remove);
            Cards.Add(added);
            Changed();
            CardShown?.Invoke();
            return added;
        });

        await using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            card.Cancel();
            Remove(card);
        }));
        return await card.Answer;
    }

    public async Task<AgentLevel?> AskAsync(PairingRequest request, CancellationToken cancellationToken)
    {
        var card = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var added = new PairingCardViewModel(request, Remove);
            Pairings.Add(added);
            Changed();
            CardShown?.Invoke();
            return added;
        });

        await using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            card.Cancel();
            Remove(card);
        }));
        return await card.Answer;
    }

    private void Remove(PairingCardViewModel card)
    {
        if (Pairings.Remove(card))
        {
            Changed();
        }
    }

    private void Remove(ApprovalCardViewModel card)
    {
        if (Cards.Remove(card))
        {
            Changed();
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(HasCards));
        if (HasCards)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }
}
