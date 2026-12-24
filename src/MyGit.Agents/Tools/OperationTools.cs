using System.ComponentModel;
using ModelContextProtocol.Server;
using MyGit.Agents.Commands;
using MyGit.Core.Changes;
using MyGit.Core.Git;
using MyGit.Core.Operations;
using static MyGit.Agents.Tools.ToolText;

namespace MyGit.Agents.Tools;

/// <summary>
/// Goes on with a rebase, merge, cherry-pick or revert that stopped halfway, or cancels it. Going on once the conflicts
/// are resolved just happens; leaving a commit out and aborting ask first, because they can throw away conflicts the
/// user resolved by hand, and nothing brings those back.
/// </summary>
[McpServerToolType]
public sealed class OperationTools(
    AgentCaller caller,
    AgentChanges agentChanges,
    AgentApprovals approvals,
    IGitRunner git,
    ChangesService changes,
    OperationService operations,
    RebaseService rebase)
{
    [AgentCommand("continue", "Go on with a rebase, merge, cherry-pick or revert")]
    [McpServerTool(Name = "continue_operation", Destructive = false)]
    [Description("Goes on with the rebase, merge, cherry-pick or revert that stopped (get_status shows it as operation), once every conflicted file is resolved and staged. skip=true leaves the commit it stopped at out instead; for that the user is asked in My Git first." + NeedsLocal)]
    public Task<string> ContinueOperation(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("true: leave out the commit it stopped at, and go on with the rest (not for a merge).")] bool skip = false,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "continue_operation", AgentLevel.Local, async info =>
        {
            var state = await StoppedAsync(info.Path, cancellationToken);
            if (skip)
            {
                if (!state.CanSkip)
                {
                    throw new AgentToolException($"{Capital(Name(state))} has no commit to leave out here.");
                }

                await approvals.RequireAsync(new ApprovalRequest(
                    caller.Agent, info.Name, ApprovalKind.AbandonOperation, "leave out a commit", $"{info.Name} · {Name(state)}",
                    [state.CurrentCommit ?? "The commit it stopped at"], "Its changes won't be in the result.", "Leave out"), cancellationToken);
                await RequireSameAsync(info.Path, state, cancellationToken);
            }
            else
            {
                await RequireResolvedAsync(info.Path, cancellationToken);
            }

            var outcome = skip
                ? await operations.SkipAsync(info.Path, state.Kind, cancellationToken)
                : await operations.ContinueAsync(info.Path, state.Kind, cancellationToken);
            if (outcome == ContinueOutcome.StoppedAgain)
            {
                return new ChangeDone((await operations.GetStateAsync(info.Path, cancellationToken)).IsEditStop
                    ? $"{Capital(Name(state))} went on and stopped so a commit can be changed; call continue_operation when that's done"
                    : $"{Capital(Name(state))} went on and stopped on the next conflicts. {HowToResolve}");
            }

            return new ChangeDone($"Finished {Name(state)}{await BringStashBackAsync(info.Path, cancellationToken)}");
        });

    [AgentCommand("abort", "Cancel a rebase, merge, cherry-pick or revert that stopped")]
    [McpServerTool(Name = "abort_operation", Destructive = true)]
    [Description("Cancels the rebase, merge, cherry-pick or revert that stopped: everything goes back to how it was before it, and conflicts resolved so far are lost." + Asks + NeedsLocal)]
    public Task<string> AbortOperation(
        [Description(ToolText.RepositoryArgument)] string repository,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "abort_operation", AgentLevel.Local, async info =>
        {
            var state = await StoppedAsync(info.Path, cancellationToken);
            var what = state.Branch is { } branch ? $"{Name(state)} of {branch}" : Name(state);
            await approvals.RequireAsync(new ApprovalRequest(
                caller.Agent, info.Name, ApprovalKind.AbandonOperation, $"abort {what}", info.Name,
                ["Everything goes back to how it was before it started."], "Conflicts you resolved so far are lost.", "Abort"), cancellationToken);
            await RequireSameAsync(info.Path, state, cancellationToken);

            await operations.AbortAsync(info.Path, state.Kind, cancellationToken);
            return new ChangeDone($"Aborted {what}{await BringStashBackAsync(info.Path, cancellationToken)}");
        });

    private async Task<OperationState> StoppedAsync(string path, CancellationToken cancellationToken) =>
        await operations.GetStateAsync(path, cancellationToken) is { IsActive: true } state
            ? state
            : throw new AgentToolException("Nothing stopped halfway here, so there's nothing to continue or abort.");

    // The user can press Continue while the card is up: then this isn't what they were asked about anymore.
    private async Task RequireSameAsync(string path, OperationState shown, CancellationToken cancellationToken)
    {
        if (await operations.GetStateAsync(path, cancellationToken) != shown)
        {
            throw new AgentToolException("It moved on while the user was being asked, so nothing was done. get_status shows where it is now.");
        }
    }

    private async Task RequireResolvedAsync(string path, CancellationToken cancellationToken)
    {
        var status = await changes.GetStatusAsync(path, cancellationToken);
        var conflicted = status.Unstaged.Concat(status.Staged)
            .Where(change => change.Kind == ChangeKind.Conflicted).Select(change => change.Path).Distinct(StringComparer.Ordinal).ToList();
        if (conflicted.Count > 0)
        {
            throw new AgentToolException($"Still in conflict: {string.Join(", ", conflicted)}. Resolve and stage {(conflicted.Count == 1 ? "it" : "them")} first.");
        }

        // Staging a file marks it as resolved even with the <<<<<<< lines still in it, and they'd be committed.
        var check = await git.RunAsync(path, ["diff", "--cached", "--check"], cancellationToken: cancellationToken);
        var marked = check.OutputLines
            .Where(line => line.EndsWith("leftover conflict marker", StringComparison.Ordinal))
            .Select(line => line.Split(':')[0]).Distinct(StringComparer.Ordinal).ToList();
        if (marked.Count > 0)
        {
            throw new AgentToolException(
                $"Conflict markers (<<<<<<<, =======, >>>>>>>) are still in {string.Join(", ", marked)}. Remove them and stage again; if they belong there, the user can press Continue in My Git.");
        }
    }

    // Uncommitted changes put aside before a rebase come back once it's over.
    private async Task<string> BringStashBackAsync(string path, CancellationToken cancellationToken) =>
        await rebase.RestorePendingStashAsync(path, cancellationToken)
            ? string.Empty
            : "; the uncommitted changes put aside before it clash with the files as they are now (get_status shows which)";

    private static string Name(OperationState state) => state.Kind switch
    {
        OperationKind.Rebase => "the rebase",
        OperationKind.Merge => "the merge",
        OperationKind.CherryPick => "the cherry-pick",
        _ => "the revert",
    };

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
