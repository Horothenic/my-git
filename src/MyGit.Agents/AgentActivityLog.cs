using System.Globalization;
using System.Text.Json;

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
    Func<CancellationToken, Task<string?>>? undo,
    DateTimeOffset? happenedAt = null,
    bool wasUndone = false)
{
    private readonly Lock _lock = new();
    private Func<CancellationToken, Task<string?>>? _undo = undo;

    public string Id { get; } = id;

    public PairedAgent Agent { get; } = agent;

    public string Repository { get; } = repository;

    public string Tool { get; } = tool;

    public string Summary { get; } = summary;

    public string? Error { get; } = error;

    public DateTimeOffset HappenedAt { get; } = happenedAt ?? DateTimeOffset.Now;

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

    public bool WasUndone { get; private set; } = wasUndone;

    /// <summary>Raised after it was taken back, for the log to save that.</summary>
    internal event Action? Undone;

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

        if (problem is null)
        {
            Undone?.Invoke();
        }

        return problem;
    }
}

/// <summary>An agent's change that's running now: the window shows it where the user would see their own.</summary>
public sealed record AgentWork(string Id, PairedAgent Agent, string RepositoryPath, string Tool, string? Subject);

/// <summary>
/// What agents changed, newest first (the last 200). Reads aren't logged; changes and refused changes are. Saved, so
/// it's still there the next time My Git opens; what was done before then can be read, but not undone anymore.
/// Thread-safe: tools add from server threads, the app reads it on its own.
/// </summary>
public sealed class AgentActivityLog
{
    public const int Capacity = 200;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? _filePath;

    private readonly Lock _lock = new();
    private readonly LinkedList<AgentActivity> _entries = new();
    private int _next;

    /// <param name="filePath">Where it's saved (null: only in memory, for tests).</param>
    public AgentActivityLog(string? filePath = null)
    {
        _filePath = filePath;
        foreach (var saved in Load(filePath))
        {
            // Only who it was is saved, not what the agent could do or its token's hash.
            var agent = new PairedAgent(saved.AgentId, saved.AgentName, AgentLevel.Read, string.Empty, default);
            _entries.AddLast(new AgentActivity(
                NextId(), agent, saved.Repository, saved.Tool, saved.Summary, saved.Error, undo: null, saved.HappenedAt, saved.WasUndone));
        }
    }

    public static string DefaultFilePath => Core.Platform.AppPaths.DataFile("agent-activity.json");

    /// <summary>Raised on a server thread after an entry is added.</summary>
    public event Action<AgentActivity>? Added;

    /// <summary>A change started (on a server thread). <see cref="WorkEnded"/> follows, before its entry is added.</summary>
    public event Action<AgentWork>? WorkStarted;

    public event Action<AgentWork>? WorkEnded;

    private int _nextWork;

    public AgentWork Begin(PairedAgent agent, string repositoryPath, string tool, string? subject)
    {
        var work = new AgentWork(Interlocked.Increment(ref _nextWork).ToString(CultureInfo.InvariantCulture), agent, repositoryPath, tool, subject);
        WorkStarted?.Invoke(work);
        return work;
    }

    public void End(AgentWork work) => WorkEnded?.Invoke(work);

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
            entry = new AgentActivity(NextId(), agent, repository, tool, summary, error, error is null ? undo : null);
            _entries.AddFirst(entry);
            while (_entries.Count > Capacity)
            {
                _entries.RemoveLast();
            }

            Save();
        }

        entry.Undone += () =>
        {
            lock (_lock)
            {
                Save();
            }
        };
        Added?.Invoke(entry);
        return entry;
    }

    // Called with the lock held (or before anyone else can see this log).
    private string NextId() => (++_next).ToString(CultureInfo.InvariantCulture);

    // Called with the lock held.
    private void Save()
    {
        if (_filePath is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var saved = _entries.Select(entry => new SavedActivity(
                entry.Agent.Id, entry.Agent.Name, entry.Repository, entry.Tool, entry.Summary, entry.Error, entry.HappenedAt, entry.WasUndone)).ToList();
            File.WriteAllText(_filePath, JsonSerializer.Serialize(saved, JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The change itself was made: not being able to write it down must not fail it. The list still shows it.
        }
    }

    private static IReadOnlyList<SavedActivity> Load(string? filePath)
    {
        try
        {
            return File.Exists(filePath) ? JsonSerializer.Deserialize<List<SavedActivity>>(File.ReadAllText(filePath), JsonOptions) ?? [] : [];
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return []; // a damaged file: start a new list
        }
    }

    private sealed record SavedActivity(
        string AgentId, string AgentName, string Repository, string Tool, string Summary, string? Error, DateTimeOffset HappenedAt, bool WasUndone);
}
