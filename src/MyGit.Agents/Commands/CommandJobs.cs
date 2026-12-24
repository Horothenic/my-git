using System.Globalization;
using Microsoft.Extensions.DependencyInjection;

namespace MyGit.Agents.Commands;

/// <summary>
/// Commands on their way. A command isn't tied to the call that asked for it: agents stop a command that takes long,
/// and the user may need minutes to answer a card. So the call waits a moment, then says it isn't there yet and under
/// which number; "mygit wait 3" picks it up. The card stays until it's answered or its time is up.
/// </summary>
public sealed class CommandJobs : IDisposable
{
    /// <summary>How long a call waits: under the limit agents put on a command.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(45);

    // Long enough to come back for the answer after doing something else.
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly AgentStore _agents;
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _lock = new();
    private readonly List<Job> _jobs = [];
    private int _last;

    public CommandJobs(IServiceScopeFactory scopes, AgentStore agents)
    {
        _scopes = scopes;
        _agents = agents;
        _agents.Changed += WithdrawChanged;
    }

    private sealed class Job(int number, PairedAgent agent, CommandRequest request, AgentApprovals approvals)
    {
        public int Number { get; } = number;

        public PairedAgent Agent { get; } = agent;

        public CommandRequest Request { get; } = request;

        public AgentApprovals Approvals { get; } = approvals;

        public Task<CommandResponse> Answer { get; set; } = null!;

        public DateTimeOffset Started { get; } = DateTimeOffset.Now;

        public bool IsSame(PairedAgent other, CommandRequest asked) =>
            Agent.Id == other.Id && Request.Folder == asked.Folder && Request.Arguments.SequenceEqual(asked.Arguments);
    }

    /// <summary>Runs a command, or picks up ("wait") or takes back ("cancel") one that's on its way.</summary>
    public async Task<CommandResponse> RunAsync(PairedAgent agent, CommandRequest request, CancellationToken hungUp)
    {
        try
        {
            switch (request.Arguments.ToArray())
            {
                case ["wait", .. var rest]:
                    var (number, wait) = Which(rest);
                    return await AnswerAsync(Find(agent, number), wait ?? DefaultWait, hungUp);
                case ["cancel", .. var rest]:
                    var job = Find(agent, Which(rest).Number);
                    return job.Approvals.Withdraw("The agent took it back. Nothing was done.")
                        ? new CommandResponse(CommandExit.Done, $"Took back {Written(job)}; nothing was done.\n")
                        : throw new AgentToolException($"{Written(job)} isn't waiting for an answer, so there's nothing to take back. How it went: mygit wait {job.Number}");
                default:
                    return await AnswerAsync(Start(agent, request), Wait(request) ?? DefaultWait, hungUp);
            }
        }
        catch (CommandUsageException exception)
        {
            return new CommandResponse(CommandExit.Usage, string.Empty, exception.Message);
        }
        catch (AgentToolException exception)
        {
            return new CommandResponse(CommandExit.Failed, string.Empty, exception.Message);
        }
    }

    private Job Start(PairedAgent agent, CommandRequest request)
    {
        lock (_lock)
        {
            _jobs.RemoveAll(job => job.Answer.IsCompleted && DateTimeOffset.Now - job.Started > KeepFor);

            // Asked again while the card is still up: the same card, not a second one.
            if (_jobs.LastOrDefault(job => job.IsSame(agent, request) && job.Approvals.Waiting is not null) is { } already)
            {
                return already;
            }

            var scope = _scopes.CreateAsyncScope();
            var added = new Job(++_last, agent, request, scope.ServiceProvider.GetRequiredService<AgentApprovals>());
            added.Answer = Task.Run(async () =>
            {
                await using (scope)
                {
                    return await scope.ServiceProvider.GetRequiredService<CommandRunner>().RunAsync(agent, request, _closing.Token);
                }
            });
            _jobs.Add(added);
            return added;
        }
    }

    private static async Task<CommandResponse> AnswerAsync(Job job, TimeSpan wait, CancellationToken hungUp)
    {
        await Task.WhenAny(job.Answer, Task.Delay(wait, hungUp));
        if (job.Answer.IsCompleted)
        {
            return await job.Answer;
        }

        var state = job.Approvals.Waiting is { } card
            ? $"Waiting for the user's OK in My Git to {card.Action}. It goes ahead once they allow it: don't run it again."
            : $"Still working on {Written(job)}.";
        return new CommandResponse(CommandExit.Waiting, string.Empty, $"{state}\nHow it went: mygit wait {job.Number}", job.Number);
    }

    // The one with this number, or the agent's last one (its call may have been stopped before it got the number).
    private Job Find(PairedAgent agent, int? number)
    {
        lock (_lock)
        {
            return _jobs.LastOrDefault(job => job.Agent.Id == agent.Id && (number is null || job.Number == number))
                ?? throw new AgentToolException(number is null ? "Nothing is on its way." : $"There's no command {number} on its way.");
        }
    }

    private static (int? Number, TimeSpan? Wait) Which(string[] words) => words switch
    {
        [] => (null, null),
        [var number] when TryNumber(number, out var which) => (which, null),
        [var number, "--wait", var seconds] when TryNumber(number, out var which) && TryNumber(seconds, out var wait) => (which, TimeSpan.FromSeconds(Math.Min(wait, 3600))),
        ["--wait", var seconds] when TryNumber(seconds, out var wait) => (null, TimeSpan.FromSeconds(Math.Min(wait, 3600))),
        _ => throw new CommandUsageException("Usage: mygit wait [<number>] [--wait <seconds>], or mygit cancel [<number>]"),
    };

    private static bool TryNumber(string text, out int number) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private static TimeSpan? Wait(CommandRequest request)
    {
        try
        {
            return CommandHelp.For(request.Arguments) is null ? CommandLine.Parse(request.Arguments).Wait : null;
        }
        catch (CommandUsageException)
        {
            return null; // it says so itself when it runs
        }
    }

    private static string Written(Job job) => $"\"mygit {AgentCommand.Find(job.Request.Arguments)?.Name ?? job.Request.Arguments.FirstOrDefault()}\"";

    // Revoked, or allowed less (or more) than when it asked: what's on the card isn't what it may do now.
    private void WithdrawChanged()
    {
        var now = _agents.Agents.ToDictionary(agent => agent.Id, agent => agent.Level);
        List<Job> changed;
        lock (_lock)
        {
            changed = [.. _jobs.Where(job => !now.TryGetValue(job.Agent.Id, out var level) || level != job.Agent.Level)];
        }

        foreach (var job in changed)
        {
            job.Approvals.Withdraw("Its access changed in My Git while the user was being asked. Nothing was done.");
        }
    }

    /// <summary>My Git closes or agent access is turned off: cards go, and what's running stops.</summary>
    public void Dispose()
    {
        _agents.Changed -= WithdrawChanged;
        _closing.Cancel();
    }
}
