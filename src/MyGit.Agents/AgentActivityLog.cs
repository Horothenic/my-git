namespace MyGit.Agents;

/// <summary>One change an agent made (or tried to), for the activity log in the app.</summary>
/// <param name="Agent">Who did it.</param>
/// <param name="Repository">The repository's name in My Git.</param>
/// <param name="Tool">e.g. "commit".</param>
/// <param name="Summary">What it did, in a line, e.g. "Committed “Fix login” (3 files)".</param>
/// <param name="Error">Why it didn't happen, or null when it did.</param>
public sealed class AgentActivity(
    string id,
    PairedAgent agent,
    string repository,
    string tool,
    string summary,
    string? error,
    Func<CancellationToken, Task<string?>>? undo)
{
    private readonly Lock _lock = new();
    private Func<CancellationToken, Task<string?>>? _undo = undo;

    public string Id { get; } = id;

    public PairedAgent Agent { get; } = agent;

    public string Repository { get; } = repository;

    public string Tool { get; } = tool;

    public string Summary { get; } = summary;

    public string? Error { get; } = error;

    public DateTimeOffset HappenedAt { get; } = DateTimeOffset.Now;

    public bool Succeeded => Error is null;

    /// <summary>It can still be undone (not undone yet, and the tool knows how).</summary>
    public bool CanUndo
    {
        get
        {
            lock (_lock)
            {
                return _undo is not null;
            }
        }
    }

    public bool WasUndone { get; private set; }

    /// <summary>Takes it back. Returns why it couldn't be, or null when it was (it can't be undone twice).</summary>
    public async Task<string?> UndoAsync(CancellationToken cancellationToken = default)
    {
        Func<CancellationToken, Task<string?>>? undo;
        lock (_lock)
        {
            undo = _undo;
            _undo = null;
        }

        if (undo is null)
        {
            return "This can't be undone.";
        }

        string? problem;
        try
        {
            problem = await undo(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            problem = exception.Message;
        }

        lock (_lock)
        {
            if (problem is null)
            {
                WasUndone = true;
            }
            else
            {
                _undo = undo; // didn't happen: it can be tried again
            }
        }

        return problem;
    }
}

/// <summary>
/// What agents changed since My Git started, newest first (the last 200). Reads aren't logged; changes and refused
/// changes are. Thread-safe: tools add from server threads, the app reads it on its own.
/// </summary>
public sealed class AgentActivityLog
{
    public const int Capacity = 200;

    private readonly Lock _lock = new();
    private readonly LinkedList<AgentActivity> _entries = new();
    private int _next;

    /// <summary>Raised on a server thread after an entry is added.</summary>
    public event Action<AgentActivity>? Added;

    public IReadOnlyList<AgentActivity> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    public AgentActivity Add(
        PairedAgent agent,
        string repository,
        string tool,
        string summary,
        string? error = null,
        Func<CancellationToken, Task<string?>>? undo = null)
    {
        AgentActivity entry;
        lock (_lock)
        {
            entry = new AgentActivity((++_next).ToString(System.Globalization.CultureInfo.InvariantCulture), agent, repository, tool, summary, error, error is null ? undo : null);
            _entries.AddFirst(entry);
            while (_entries.Count > Capacity)
            {
                _entries.RemoveLast();
            }
        }

        Added?.Invoke(entry);
        return entry;
    }
}
