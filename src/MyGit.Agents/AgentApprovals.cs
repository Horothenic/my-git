namespace MyGit.Agents;

/// <summary>The critical changes that wait for your OK in My Git: on GitHub, or here when they can't be undone.</summary>
public enum ApprovalKind
{
    /// <summary>Replaces commits on GitHub (--force-with-lease).</summary>
    ForcePush,

    /// <summary>Pushes straight to the default branch (main), skipping review.</summary>
    PushToDefault,

    /// <summary>Pushes every branch of a stack in one go.</summary>
    PushStack,

    /// <summary>Merges pull requests on GitHub.</summary>
    Merge,

    /// <summary>Deletes a branch on GitHub.</summary>
    DeleteOnGitHub,

    /// <summary>After a merge: deletes the merged branches here and on GitHub, and rewrites and pushes the rest.</summary>
    SyncStack,

    /// <summary>Aborts a stopped rebase or merge, or leaves a commit out of it.</summary>
    AbandonOperation,
}

/// <summary>
/// What the card in My Git shows: "{agent} wants to {Action}", where, what exactly happens, and the button.
/// </summary>
/// <param name="Action">e.g. "force push fix-login".</param>
/// <param name="Where">e.g. "my-git · fix-login → origin/fix-login".</param>
/// <param name="Lines">What happens, one line each (commits, branches, pull requests).</param>
/// <param name="Warning">A red line under them, e.g. "Replaces 2 commits on GitHub.", or null.</param>
/// <param name="ConfirmLabel">The button, e.g. "Force push".</param>
public sealed record ApprovalRequest(
    PairedAgent Agent,
    string Repository,
    ApprovalKind Kind,
    string Action,
    string Where,
    IReadOnlyList<string> Lines,
    string? Warning,
    string ConfirmLabel)
{
    /// <summary>When it's denied if nobody answers (set by <see cref="AgentApprovals"/>).</summary>
    public DateTimeOffset Deadline { get; init; }

    public bool IsDanger => Kind is ApprovalKind.ForcePush or ApprovalKind.DeleteOnGitHub or ApprovalKind.AbandonOperation;
}

/// <summary>The app's side: shows the card and waits for Allow or Deny.</summary>
public interface IAgentApprover
{
    /// <summary>True for Allow. Cancelled when the time is up or the agent hung up: then the card goes away.</summary>
    Task<bool> AskAsync(ApprovalRequest request, CancellationToken cancellationToken);
}

/// <summary>Asks before a critical change, and refuses it (with why) unless you allow it in time. One per call.</summary>
public sealed class AgentApprovals(IAgentApprover? approver, TimeSpan? timeout = null)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private CancellationTokenSource? _asking;
    private string? _withdrawn;

    /// <summary>What the user is being asked right now, or null.</summary>
    public ApprovalRequest? Waiting { get; private set; }

    /// <summary>Takes the card away, and the change is refused with this reason. False when nothing is being asked.</summary>
    public bool Withdraw(string reason)
    {
        lock (_lock)
        {
            if (_asking is null)
            {
                return false;
            }

            _withdrawn = reason;
            _asking.Cancel();
            return true;
        }
    }

    public TimeSpan Timeout { get; } = timeout ?? DefaultTimeout;

    /// <summary>Returns when allowed; throws <see cref="AgentToolException"/> when denied or not answered.</summary>
    public async Task RequireAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        if (approver is null)
        {
            throw new AgentToolException("This needs the user's OK in My Git, and My Git can't ask right now. Nothing was done.");
        }

        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(Timeout);
        lock (_lock)
        {
            _asking = timer;
            Waiting = request;
        }

        bool allowed;
        try
        {
            allowed = await approver.AskAsync(request with { Deadline = DateTimeOffset.Now + Timeout }, timer.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentToolException(_withdrawn ?? $"Nobody answered in My Git within {Describe(Timeout)}, so it wasn't done. Ask the user, then try again.");
        }
        finally
        {
            lock (_lock)
            {
                _asking = null;
                Waiting = null;
            }
        }

        if (_withdrawn is not null)
        {
            throw new AgentToolException(_withdrawn); // taken back just before the answer
        }

        if (!allowed)
        {
            throw new AgentToolException("The user denied this in My Git. Nothing was done; don't try again unless they ask.");
        }
    }

    private static string Describe(TimeSpan time) =>
        time.TotalMinutes >= 1 ? $"{time.TotalMinutes:0} minute{(time.TotalMinutes >= 2 ? "s" : string.Empty)}" : $"{time.TotalSeconds:0} seconds";
}
