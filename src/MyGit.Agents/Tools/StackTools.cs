using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using MyGit.Core.Branches;
using MyGit.Core.Git;
using MyGit.Core.History;
using MyGit.Core.Operations;
using MyGit.Core.Repositories;
using MyGit.Core.Stacks;

namespace MyGit.Agents.Tools;

/// <summary>
/// What the Stacks tab does, for agents: making stacks, adding and removing branches, restacking (all local, with
/// Undo), opening a pull request for each branch, and syncing after a merge (which deletes branches on GitHub, so it
/// waits for the user's OK). Pushing and merging a stack are in <see cref="OutwardTools"/>.
/// </summary>
[McpServerToolType]
public sealed class StackTools(
    AgentCaller caller,
    AgentChanges agentChanges,
    AgentApprovals approvals,
    IAgentGitHub gitHub,
    IGitRunner git,
    RepositoryService repositoryService,
    StackService stacks,
    HistoryService history,
    BranchService branches)
{
    private const string NeedsLocal = " Needs \"Read and local changes\" access.";
    private const string NeedsEverything = " Needs \"Everything\" access.";
    private const string Asks = " The user is asked in My Git first: the call waits for their answer (up to 2 minutes) and fails if they deny it.";

    [McpServerTool(Name = "create_stack", Destructive = false)]
    [Description("Makes a stack out of existing local branches, each built on the one before (like New stack in My Git's Stacks tab). Pass branches bottom first, or top=<branch> to take the branches below it in its history. Nothing about the branches changes; restack if they don't sit on each other yet." + NeedsLocal)]
    public Task<string> CreateStack(
        [Description("A name from list_repositories.")] string repository,
        [Description("The branches, bottom first: the first sits on the default branch, each next one on the one before.")] string[]? branches = null,
        [Description("Instead of branches: the top branch; the local branches in its history (not in the default branch) go below it.")] string? top = null,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "create_stack", AgentLevel.Local, async info =>
        {
            var trunk = await stacks.GetTrunkAsync(info.Path, cancellationToken);
            IReadOnlyList<string> bottomFirst;
            if (branches is { Length: > 0 })
            {
                bottomFirst = [.. branches.Select(branch => branch.Trim()).Distinct(StringComparer.Ordinal)];
            }
            else if (!string.IsNullOrWhiteSpace(top))
            {
                await RequireLocalAsync(info.Path, top.Trim(), cancellationToken);
                bottomFirst = [.. (await stacks.FindCandidatesAsync(info.Path, top.Trim(), trunk, cancellationToken))
                    .Where(candidate => candidate.IsSuggested).Select(candidate => candidate.Name).Reverse()];
                if (bottomFirst.Count == 0)
                {
                    throw new AgentToolException($"{top.Trim()} has no commits that {trunk} doesn't, so there's nothing to stack.");
                }
            }
            else
            {
                throw new AgentToolException("Pass branches (bottom first), or top=<the top branch>.");
            }

            var existing = await stacks.GetStacksAsync(info.Path, cancellationToken);
            foreach (var branch in bottomFirst)
            {
                if (branch == trunk)
                {
                    throw new AgentToolException($"{trunk} is the default branch: stacks sit on it, it can't be in one.");
                }

                await RequireLocalAsync(info.Path, branch, cancellationToken);
                if (existing.FirstOrDefault(stack => stack.Contains(branch)) is { } already)
                {
                    throw new AgentToolException($"{branch} is already in the stack {already.Name}. add_to_stack puts a branch on a stack's top.");
                }
            }

            await stacks.CreateStackAsync(info.Path, trunk, bottomFirst, cancellationToken);
            return new ChangeDone($"Made a stack on {trunk}: {string.Join(" → ", bottomFirst)}", async token =>
            {
                foreach (var branch in bottomFirst.Reverse())
                {
                    await stacks.RemoveAsync(info.Path, branch, token);
                }

                return null;
            });
        });

    [McpServerTool(Name = "stack_branch_on_top", Destructive = false)]
    [Description("Creates a new branch on top of a branch (default: the current one) and switches to it, like Stack on top in My Git. On the default branch it starts a new stack; on a branch that isn't in a stack, that branch becomes the bottom of one. Uncommitted changes come along." + NeedsLocal)]
    public Task<string> StackBranchOnTop(
        [Description("A name from list_repositories.")] string repository,
        [Description("The new branch's name, e.g. \"feature/next-step\".")] string name,
        [Description("The branch it goes on (a stack's top, or any branch). Default: the current branch.")] string? onto = null,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "stack_branch_on_top", AgentLevel.Local, async info =>
        {
            name = name.Trim();
            if (await history.ValidateBranchNameAsync(info.Path, name, cancellationToken) is { } problem)
            {
                throw new AgentToolException(problem);
            }

            var previous = await repositoryService.GetCurrentBranchAsync(info.Path, cancellationToken);
            var target = string.IsNullOrWhiteSpace(onto)
                ? previous ?? throw new AgentToolException("You're not on a branch; pass onto.")
                : onto.Trim();
            await RequireLocalAsync(info.Path, target, cancellationToken);
            var trunk = await stacks.GetTrunkAsync(info.Path, cancellationToken);
            var wasStacked = (await stacks.GetStacksAsync(info.Path, cancellationToken)).Any(stack => stack.Contains(target));

            await stacks.CreateOnTopAsync(info.Path, name, trunk, target, cancellationToken);
            var tip = await branches.GetTipAsync(info.Path, name, cancellationToken);
            return new ChangeDone($"Created {name} on top of {target} and switched to it", async token =>
            {
                if (await branches.GetTipAsync(info.Path, name, token) != tip)
                {
                    return $"{name} has new commits since, so it was kept.";
                }

                if (await repositoryService.GetCurrentBranchAsync(info.Path, token) == name)
                {
                    if (previous is null || await branches.SwitchAsync(info.Path, previous, stash: false, token) != SwitchOutcome.Done)
                    {
                        return previous is null
                            ? $"You're on {name} and there was no branch before it to go back to."
                            : $"Couldn't switch back to {previous}: uncommitted changes would be overwritten.";
                    }
                }

                await branches.DeleteAsync(info.Path, name, force: true, token);
                if (!wasStacked && target != trunk)
                {
                    await stacks.RemoveAsync(info.Path, target, token); // it only became the bottom of a stack for this
                }

                return null;
            });
        });

    [McpServerTool(Name = "add_to_stack", Destructive = false)]
    [Description("Puts an existing local branch that isn't in a stack on top of a stack. Nothing about the branch changes; if it doesn't start from the stack's top yet, restack moves it there." + NeedsLocal)]
    public Task<string> AddToStack(
        [Description("A name from list_repositories.")] string repository,
        [Description("The branch to add.")] string branch,
        [Description("Any branch in the stack it goes on. Default: the current branch.")] string? stack = null,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "add_to_stack", AgentLevel.Local, async info =>
        {
            branch = branch.Trim();
            await RequireLocalAsync(info.Path, branch, cancellationToken);
            var target = await FindStackAsync(info.Path, stack, cancellationToken);
            var top = target.Top.Name;
            await stacks.AddExistingAsync(info.Path, branch, top, target.Trunk, cancellationToken);

            var now = (await stacks.GetStacksAsync(info.Path, cancellationToken)).First(other => other.Contains(branch));
            var moved = now.Branches[^1].NeedsRestack ? $"; it doesn't start from {top} yet, so the stack needs a restack (restack)" : string.Empty;
            return new ChangeDone($"Put {branch} on top of the stack {target.Name} (on {top}){moved}", async token =>
            {
                await stacks.RemoveAsync(info.Path, branch, token);
                return null;
            });
        });

    [McpServerTool(Name = "remove_from_stack", Destructive = false)]
    [Description("Takes a branch out of its stack (the branch itself stays, with its commits). A branch above it then sits on the one below it." + NeedsLocal)]
    public Task<string> RemoveFromStack(
        [Description("A name from list_repositories.")] string repository,
        [Description("The branch to take out.")] string branch,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "remove_from_stack", AgentLevel.Local, async info =>
        {
            branch = branch.Trim();
            var stack = await FindStackAsync(info.Path, branch, cancellationToken);
            var index = stack.Branches.ToList().FindIndex(entry => entry.Name == branch);
            var child = index + 1 < stack.Branches.Count ? stack.Branches[index + 1].Name : null;
            var saved = new List<(string Key, string? Value)>();
            foreach (var name in new[] { branch, child }.OfType<string>())
            {
                saved.Add(($"branch.{name}.mygit-parent", await GetConfigAsync(info.Path, $"branch.{name}.mygit-parent", cancellationToken)));
                saved.Add(($"branch.{name}.mygit-base", await GetConfigAsync(info.Path, $"branch.{name}.mygit-base", cancellationToken)));
            }

            await stacks.RemoveAsync(info.Path, branch, cancellationToken);
            return new ChangeDone(
                child is null ? $"Took {branch} out of the stack {stack.Name}" : $"Took {branch} out of the stack {stack.Name}; {child} now sits on {stack.Branches[index].Parent}",
                async token =>
                {
                    foreach (var (key, value) in saved)
                    {
                        await SetConfigAsync(info.Path, key, value, token);
                    }

                    return null;
                });
        });

    [McpServerTool(Name = "restack", Destructive = false)]
    [Description("Moves a stack's branches back on top of each other after a lower branch (or the default branch it's on) changed, like Restack in My Git: each branch's own commits are replayed on the new version of the one below. If it stops on conflicts, the user resolves them in My Git and presses Continue; then call restack again for the rest. Push afterwards with push_stack." + NeedsLocal)]
    public Task<string> Restack(
        [Description("A name from list_repositories.")] string repository,
        [Description("Any branch in the stack. Default: the current branch.")] string? branch = null,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "restack", AgentLevel.Local, async info =>
        {
            var stack = await FindStackAsync(info.Path, branch, cancellationToken);
            if (!stack.NeedsRestack)
            {
                throw new AgentToolException($"{stack.Name} doesn't need a restack: every branch sits on the one below.");
            }

            var current = await repositoryService.GetCurrentBranchAsync(info.Path, cancellationToken);
            var before = new List<(string Branch, string Tip, string? Base)>();
            foreach (var entry in stack.Branches)
            {
                before.Add((entry.Name, await branches.GetTipAsync(info.Path, entry.Name, cancellationToken) ?? string.Empty,
                    await GetConfigAsync(info.Path, $"branch.{entry.Name}.mygit-base", cancellationToken)));
            }

            var outcome = await stacks.RestackAsync(info.Path, stack, current, autoStash: true, cancellationToken);
            if (outcome is RebaseOutcome.Conflict or RebaseOutcome.Stopped)
            {
                return new ChangeDone(
                    $"Restacking {stack.Name} stopped on a conflict. The user resolves it in My Git and presses Continue; then call restack again for the rest");
            }

            var after = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, _, _) in before)
            {
                after[name] = await branches.GetTipAsync(info.Path, name, cancellationToken) ?? string.Empty;
            }

            var moved = before.Count(entry => after[entry.Branch] != entry.Tip);

            return new ChangeDone($"Restacked {stack.Name}: {Plural(moved, "branch")} moved", async token =>
            {
                foreach (var (name, _, _) in before)
                {
                    if (await branches.GetTipAsync(info.Path, name, token) != after[name])
                    {
                        return $"{name} changed since the restack, so nothing was put back (that would lose what's new on it).";
                    }
                }

                // The branch you're on goes first: git refuses it when your uncommitted changes are in the way, and then nothing moved.
                var on = await repositoryService.GetCurrentBranchAsync(info.Path, token);
                foreach (var (name, tip, @base) in before.OrderByDescending(entry => entry.Branch == on))
                {
                    string[] arguments = name == on ? ["reset", "--quiet", "--keep", tip] : ["update-ref", $"refs/heads/{name}", tip, after[name]];
                    var result = await git.RunAsync(info.Path, arguments, cancellationToken: token);
                    if (!result.Succeeded)
                    {
                        return $"Couldn't put {name} back: {result.StandardError.Trim()}";
                    }

                    await SetConfigAsync(info.Path, $"branch.{name}.mygit-base", @base, token);
                }

                return null;
            });
        }, subject: branch);

    [McpServerTool(Name = "create_stack_pull_requests", Destructive = false)]
    [Description("Opens a pull request for every branch of a stack that doesn't have one, bottom first, each into the branch below (like Create PRs in My Git), adds the stack list to every description, and links them as a stack on GitHub. Titles and descriptions come from each branch's commits. Every branch must be pushed as it is here (push_stack first)." + NeedsEverything)]
    public Task<string> CreateStackPullRequests(
        [Description("A name from list_repositories.")] string repository,
        [Description("Any branch in the stack. Default: the current branch.")] string? branch = null,
        [Description("true: open them as drafts.")] bool draft = false,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "create_stack_pull_requests", AgentLevel.Outward, async info =>
        {
            var stack = await FindStackAsync(info.Path, branch, cancellationToken);
            if (stack.NeedsRestack)
            {
                throw new AgentToolException($"{stack.Name} needs a restack first (restack, then push_stack).");
            }

            foreach (var entry in stack.Branches)
            {
                var remote = $"refs/remotes/origin/{entry.Name}";
                if (!(await git.RunAsync(info.Path, ["rev-parse", "--verify", "--quiet", remote], cancellationToken: cancellationToken)).Succeeded
                    || await CountAsync(info.Path, $"{remote}..refs/heads/{entry.Name}", cancellationToken) > 0)
                {
                    throw new AgentToolException($"{entry.Name} isn't on GitHub as it is here. Push the stack first (push_stack).");
                }
            }

            var open = (await gitHub.ListPullRequestsAsync(info.Path, cancellationToken)).Where(IsOpen).ToList();
            var numbers = new List<int>();
            var created = new List<int>();
            foreach (var entry in stack.Branches)
            {
                if (open.FirstOrDefault(pullRequest => pullRequest.Head == entry.Name) is { } existing)
                {
                    numbers.Add(existing.Number);
                    continue;
                }

                var from = entry.Parent == stack.Trunk && (await git.RunAsync(info.Path, ["rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{stack.Trunk}"], cancellationToken: cancellationToken)).Succeeded
                    ? $"origin/{stack.Trunk}"
                    : entry.Parent;
                var subjects = await LinesAsync(info.Path, ["log", "--reverse", "--format=%s", $"{from}..refs/heads/{entry.Name}"], cancellationToken);
                var title = subjects.Count > 0 ? subjects[0] : entry.Name;
                var body = subjects.Count > 1 ? string.Join("\n", subjects.Select(subject => $"- {subject}")) : string.Empty;
                var pullRequest = await gitHub.CreatePullRequestAsync(info.Path, entry.Name, entry.Parent, title, body, draft, cancellationToken);
                numbers.Add(pullRequest.Number);
                created.Add(pullRequest.Number);
            }

            for (var index = 0; index < numbers.Count; index++)
            {
                var body = await gitHub.GetBodyAsync(info.Path, numbers[index], cancellationToken);
                var updated = StackDescription.Apply(body, StackDescription.Section(stack.Trunk, numbers, index));
                if (updated != body.ReplaceLineEndings("\n"))
                {
                    await gitHub.SetBodyAsync(info.Path, numbers[index], updated, cancellationToken);
                }
            }

            var linked = await gitHub.LinkStackAsync(info.Path, numbers, cancellationToken) is { } said ? $"; {said}" : string.Empty;
            return new ChangeDone(created.Count == 0
                ? $"Every branch of {stack.Name} already has a pull request; updated the stack list in {Plural(numbers.Count, "description")}{linked}"
                : $"Opened {string.Join(", ", created.Select(number => $"#{number}"))} for the stack {stack.Name}{linked}");
        }, subject: branch);

    [McpServerTool(Name = "sync_stack", Destructive = true)]
    [Description("After a stack's bottom pull request(s) were merged on GitHub, like Sync stack in My Git: deletes the merged branches here and on GitHub, rebases the rest onto the default branch without their commits, pushes them (with lease), and points the new bottom's pull request at the default branch. A conflict stops it; the user resolves it in My Git, then call restack and push_stack." + Asks + NeedsEverything)]
    public Task<string> SyncStack(
        [Description("A name from list_repositories.")] string repository,
        [Description("Any branch in the stack. Default: the current branch.")] string? branch = null,
        CancellationToken cancellationToken = default) =>
        agentChanges.RunAsync(repository, "sync_stack", AgentLevel.Outward, async info =>
        {
            var stack = await FindStackAsync(info.Path, branch, cancellationToken);
            var all = await gitHub.ListPullRequestsAsync(info.Path, cancellationToken);
            AgentPullRequest? Of(string name) =>
                all.FirstOrDefault(pullRequest => pullRequest.Head == name && IsOpen(pullRequest))
                ?? all.FirstOrDefault(pullRequest => pullRequest.Head == name);

            var mergedCount = stack.Branches.TakeWhile(entry => Of(entry.Name)?.State == "merged").Count();
            if (mergedCount == 0)
            {
                throw new AgentToolException($"{stack.Branches[0].Name}'s pull request isn't merged on GitHub, so there's nothing to sync.");
            }

            var merged = stack.Branches.Take(mergedCount).ToList();
            var rest = stack.Branches.Skip(mergedCount).ToList();
            var shown = await RefSnapshot.TakeAsync(
                git, info.Path, [.. stack.Branches.SelectMany(entry => new[] { $"refs/heads/{entry.Name}", $"refs/remotes/origin/{entry.Name}" })], cancellationToken);
            await approvals.RequireAsync(new ApprovalRequest(
                caller.Agent, info.Name, ApprovalKind.SyncStack, $"sync the stack {stack.Name} after its merge",
                $"{info.Name} · into {stack.Trunk}",
                [.. merged.Select(entry => $"− {entry.Name} (#{Of(entry.Name)!.Number}, merged): deleted here and on GitHub"),
                 .. rest.Select(entry => $"{entry.Name}: rebased onto {stack.Trunk} and pushed")],
                rest.Count > 0 ? $"Rewrites {Plural(rest.Count, "branch")} and pushes {(rest.Count == 1 ? "it" : "them")} with lease." : null,
                "Sync stack"), cancellationToken);

            var numbers = stack.Branches.Select(entry => Of(entry.Name)?.Number).OfType<int>().ToList();
            await shown.RequireUnchangedAsync(cancellationToken);

            var mergedNumbers = merged.Select(entry => Of(entry.Name)?.Number).OfType<int>().ToHashSet();
            var current = await repositoryService.GetCurrentBranchAsync(info.Path, cancellationToken);
            var outcome = await stacks.SyncMergedAsync(info.Path, stack, mergedCount, current, autoStash: true, cancellationToken: cancellationToken);
            var deleted = string.Join(", ", merged.Select(entry => entry.Name));
            if (rest.Count == 0)
            {
                return new ChangeDone($"Cleaned up {stack.Name}: everything was merged into {stack.Trunk}, and {deleted} {(merged.Count == 1 ? "is" : "are")} deleted");
            }

            if (outcome is RebaseOutcome.Conflict or RebaseOutcome.Stopped)
            {
                return new ChangeDone(
                    $"Deleted {deleted}; rebasing the rest stopped on a conflict. The user resolves it in My Git and presses Continue; then call restack and push_stack");
            }

            var remaining = (await stacks.GetStacksAsync(info.Path, cancellationToken)).First(other => other.Contains(rest[0].Name));
            var push = await stacks.PushAsync(info.Path, remaining, cancellationToken: cancellationToken);
            if (!push.Succeeded)
            {
                throw new AgentToolException($"Synced here, but GitHub refused the push: {(push.StandardError + push.StandardOutput).Trim()}");
            }

            if (Of(rest[0].Name) is { } bottom && IsOpen(bottom) && bottom.Base != stack.Trunk)
            {
                await gitHub.SetBaseAsync(info.Path, bottom.Number, stack.Trunk, cancellationToken);
            }

            foreach (var entry in rest)
            {
                if (Of(entry.Name) is { } pullRequest && IsOpen(pullRequest) && numbers.IndexOf(pullRequest.Number) is var index and >= 0)
                {
                    var body = await gitHub.GetBodyAsync(info.Path, pullRequest.Number, cancellationToken);
                    var updated = StackDescription.Apply(body, StackDescription.Section(stack.Trunk, numbers, index, mergedNumbers));
                    if (updated != body.ReplaceLineEndings("\n"))
                    {
                        await gitHub.SetBodyAsync(info.Path, pullRequest.Number, updated, cancellationToken);
                    }
                }
            }

            return new ChangeDone($"Synced {stack.Name}: deleted {deleted}, then rebased and pushed {string.Join(", ", rest.Select(entry => entry.Name))}");
        }, subject: branch);

    private async Task<Stack> FindStackAsync(string path, string? branch, CancellationToken cancellationToken)
    {
        var name = string.IsNullOrWhiteSpace(branch)
            ? await repositoryService.GetCurrentBranchAsync(path, cancellationToken) ?? throw new AgentToolException("You're not on a branch; pass the branch.")
            : branch.Trim();
        return (await stacks.GetStacksAsync(path, cancellationToken)).FirstOrDefault(stack => stack.Contains(name))
            ?? throw new AgentToolException($"{name} isn't in a stack. list_stacks lists them.");
    }

    private async Task RequireLocalAsync(string path, string branch, CancellationToken cancellationToken)
    {
        if (!(await git.RunAsync(path, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"], cancellationToken: cancellationToken)).Succeeded)
        {
            throw new AgentToolException($"There's no local branch \"{branch}\". list_branches lists them (a GitHub one needs switch_branch first).");
        }
    }

    private async Task<string?> GetConfigAsync(string path, string key, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(path, ["config", "--get", key], cancellationToken: cancellationToken);
        return result.Succeeded ? result.StandardOutput.Trim() : null;
    }

    private Task SetConfigAsync(string path, string key, string? value, CancellationToken cancellationToken) =>
        git.RunAsync(path, value is null ? ["config", "--unset", key] : ["config", key, value], cancellationToken: cancellationToken);

    private async Task<IReadOnlyList<string>> LinesAsync(string path, string[] arguments, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(path, arguments, cancellationToken: cancellationToken);
        return result.Succeeded ? result.OutputLines : [];
    }

    private async Task<int> CountAsync(string path, string range, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(path, ["rev-list", "--count", range], cancellationToken: cancellationToken);
        return result.Succeeded && int.TryParse(result.StandardOutput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 0;
    }

    private static bool IsOpen(AgentPullRequest pullRequest) => pullRequest.State is "open" or "draft";

    private static string Plural(int count, string word) =>
        count == 1 ? $"1 {word}" : $"{count} {(word.EndsWith("ch", StringComparison.Ordinal) ? word + "es" : word + "s")}";
}
