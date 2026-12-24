namespace MyGit.Agents.Setup;

/// <summary>What "mygit pair" sends: what the agent calls itself, and the code its terminal shows.</summary>
public sealed record PairRequest(string Name, string Code);

/// <summary>What it gets back: the token to keep, or why not.</summary>
public sealed record PairResponse(string? Token, string? Error = null);

/// <summary>An agent asks to be paired; the card shows the same code as its terminal, so you know it's that one.</summary>
public sealed record PairingRequest(string Name, string Code, DateTimeOffset Deadline);

/// <summary>Shows the pairing card and returns what you let the agent do, or null for no.</summary>
public interface IAgentPairer
{
    Task<AgentLevel?> AskAsync(PairingRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// "mygit pair": anyone on this computer can ask, only you can say yes. One at a time, and only while the command that
/// asked is still there: stop it and the card goes.
/// </summary>
public sealed class AgentPairings(AgentStore agents, IAgentPairer? pairer)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private const int LongestName = 40;

    private int _asking;

    public async Task<PairResponse> PairAsync(PairRequest request, CancellationToken hungUp)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > LongestName || name.Any(char.IsControl) || request.Code is not { Length: 4 } code || !code.All(char.IsAsciiDigit))
        {
            return new PairResponse(null, $"Give a name of up to {LongestName} letters: mygit pair --name \"Claude Code\"");
        }

        if (pairer is null)
        {
            return new PairResponse(null, "My Git can't ask the user right now.");
        }

        if (Interlocked.CompareExchange(ref _asking, 1, 0) != 0)
        {
            return new PairResponse(null, "Another agent is waiting to be paired. The user has to answer that card in My Git first.");
        }

        try
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(hungUp);
            timer.CancelAfter(Timeout);
            var level = await pairer.AskAsync(new PairingRequest(name, code, DateTimeOffset.Now + Timeout), timer.Token);
            hungUp.ThrowIfCancellationRequested(); // nobody is left to give the token to
            return level is { } allowed
                ? new PairResponse(agents.Pair(name, allowed).Token)
                : new PairResponse(null, "The user said no in My Git.");
        }
        catch (OperationCanceledException) when (!hungUp.IsCancellationRequested)
        {
            return new PairResponse(null, $"Nobody answered in My Git within {Timeout.TotalMinutes:0} minutes. Ask the user, then try again.");
        }
        finally
        {
            Volatile.Write(ref _asking, 0);
        }
    }
}
