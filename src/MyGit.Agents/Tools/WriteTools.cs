using System.ComponentModel;
using ModelContextProtocol.Server;
using MyGit.Agents.Commands;
using MyGit.Core.Branches;
using MyGit.Core.Changes;
using MyGit.Core.Commits;
using MyGit.Core.Diffs;
using MyGit.Core.Git;
using MyGit.Core.History;
using MyGit.Core.Repositories;
using MyGit.Core.Stashes;
using static MyGit.Agents.Tools.ToolText;

namespace MyGit.Agents.Tools;

/// <summary>
/// Tools that change this computer's repositories (agents with "Read and local changes" or more). Nothing here loses
/// work or leaves the computer (discard keeps a backup); GitHub is in OutwardTools. Each
/// change goes in the activity log with a way to undo it.
/// </summary>
[McpServerToolType]
public sealed class WriteTools(
    AgentCaller caller,
    AgentChanges agentChanges,
    IGitRunner git,
    AgentRepositories repositories,
    RepositoryService repositoryService,
    ChangesService changes,
    CommitService commits,
    HistoryService history,
    BranchService branches,
    StashService stashes,
    DiffService diffs,
    PartialChangesService partial)
{
    [AgentCommand("stage", "Stage files, or some hunks of one", Arguments = "paths")]
    [McpServerTool(Name = "stage", Destructive = false, Idempotent = true)]
    [Description("Stages files, like ticking them in My Git's Changes tab. Pass paths from get_status, or all=true for every change. To stage only part of a file, pass its path and the headers of the hunks from get_diff." + NeedsLocal)]
    public Task<string> Stage(
        [Description(ToolText.RepositoryArgument)] string repository,
        [RepositoryPaths, Description("Paths relative to the repository, with forward slashes.")] string[]? paths = null,
        [Description("true: stage every change instead of paths.")] bool all = false,
        [Description("With exactly one path: only these hunks of it, by their header in get_diff, e.g. \"@@ -12,3 +12,4 @@\"."), CommandOption("hunk")] string[]? hunks = null,
        CancellationToken cancellationToken = default) =>
        Change(repository, "stage", async info =>
        {
            if (hunks is { Length: > 0 })
            {
                return await MoveHunksAsync(info.Path, paths, hunks, staged: false, cancellationToken);
            }

            var chosen = await ChooseAsync(info.Path, paths, all, staged: false, cancellationToken);
            await changes.StageAsync(info.Path, chosen, cancellationToken);
            return ($"Staged {Files(chosen)}", async token =>
            {
                await changes.UnstageAsync(info.Path, chosen, token);
                return null;
            });
        });

    [AgentCommand("unstage", "Unstage files, or some hunks of one", Arguments = "paths")]
    [McpServerTool(Name = "unstage", Destructive = false, Idempotent = true)]
    [Description("Unstages files (their changes stay in the working tree). Pass paths from get_status, or all=true. For only part of a file, pass its path and the headers of the hunks from get_diff with staged=true." + NeedsLocal)]
    public Task<string> Unstage(
        [Description(ToolText.RepositoryArgument)] string repository,
        [RepositoryPaths, Description("Paths relative to the repository, with forward slashes.")] string[]? paths = null,
        [Description("true: unstage everything instead of paths.")] bool all = false,
        [Description("With exactly one path: only these hunks of it, by their header in get_diff (staged=true)."), CommandOption("hunk")] string[]? hunks = null,
        CancellationToken cancellationToken = default) =>
        Change(repository, "unstage", async info =>
        {
            if (hunks is { Length: > 0 })
            {
                return await MoveHunksAsync(info.Path, paths, hunks, staged: true, cancellationToken);
            }

            var chosen = await ChooseAsync(info.Path, paths, all, staged: true, cancellationToken);
            await changes.UnstageAsync(info.Path, chosen, cancellationToken);
            return ($"Unstaged {Files(chosen)}", async token =>
            {
                await changes.StageAsync(info.Path, chosen, token);
                return null;
            });
        });

    [AgentCommand("commit", "Commit what's staged")]
    [McpServerTool(Name = "commit", Destructive = false)]
    [Description("Commits what's staged, on the current branch (hooks run as usual). The first line of the message is the summary. amend=true replaces the last commit instead (only if it isn't pushed)." + NeedsLocal)]
    public Task<string> Commit(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("The commit message: a summary line, then optionally a blank line and a description."), CommandOption("message", Short = "m")] string message,
        [Description("true: replace the last commit with the staged changes and this message.")] bool amend = false,
        CancellationToken cancellationToken = default) =>
        Change(repository, "commit", async info =>
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                throw new AgentToolException("Write a commit message.");
            }

            var status = await changes.GetStatusAsync(info.Path, cancellationToken);
            if (!amend && status.Staged.Count == 0)
            {
                throw new AgentToolException("Nothing is staged. Stage the files first with stage (all=true stages every change).");
            }

            if (amend && await IsHeadPushedAsync(info.Path, cancellationToken))
            {
                throw new AgentToolException("The last commit is already pushed, so it isn't amended (that would need a force push). Make a new commit.");
            }

            var commit = await commits.CommitAsync(info.Path, message.Trim(), amend, cancellationToken);
            var verb = amend ? "Amended" : "Committed";
            return ($"{verb} {commit.ShortSha} “{commit.Summary}” ({Plural(commit.FileCount, "file")})",
                amend ? null : token => commits.UndoAsync(info.Path, commit, token));
        });

    [AgentCommand("branch create", "Create a branch and switch to it", Arguments = "name")]
    [McpServerTool(Name = "create_branch", Destructive = false)]
    [Description("Creates a branch at the current commit (or start_point) and switches to it, unless switch_to_it=false. Uncommitted changes come along." + NeedsLocal)]
    public Task<string> CreateBranch(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("The new branch's name, e.g. \"fix-login\".")] string name,
        [Description("Where it starts: a branch, tag or commit id. Default: the current commit."), CommandOption("from")] string? start_point = null,
        [Description("false: create it without switching to it."), CommandOption("stay", TurnsOff = true)] bool switch_to_it = true,
        CancellationToken cancellationToken = default) =>
        Change(repository, "create_branch", async info =>
        {
            name = name.Trim();
            if (await history.ValidateBranchNameAsync(info.Path, name, cancellationToken) is { } problem)
            {
                throw new AgentToolException(problem);
            }

            var start = string.IsNullOrWhiteSpace(start_point) ? "HEAD" : start_point.Trim();
            if (start != "HEAD" && await history.ResolveCommitAsync(info.Path, start, cancellationToken) is null)
            {
                throw new AgentToolException($"There's no commit, branch or tag \"{start}\" to start from.");
            }

            var previous = await repositoryService.GetCurrentBranchAsync(info.Path, cancellationToken);
            await history.CreateBranchAsync(info.Path, name, start, switch_to_it, cancellationToken);
            var tip = await branches.GetTipAsync(info.Path, name, cancellationToken);
            return (switch_to_it ? $"Created {name} and switched to it" : $"Created {name}", async token =>
            {
                if (await branches.GetTipAsync(info.Path, name, token) != tip)
                {
                    return $"{name} has new commits since, so it was kept.";
                }

                if (await repositoryService.GetCurrentBranchAsync(info.Path, token) == name)
                {
                    if (previous is null)
                    {
                        return $"You're on {name} and there was no branch before it to go back to.";
                    }

                    if (await branches.SwitchAsync(info.Path, previous, stash: false, token) != SwitchOutcome.Done)
                    {
                        return $"Couldn't switch back to {previous}: uncommitted changes would be overwritten.";
                    }
                }

                await branches.DeleteAsync(info.Path, name, force: true, token);
                return null;
            });
        });

    [AgentCommand("switch", "Switch to a branch", Arguments = "branch")]
    [McpServerTool(Name = "switch_branch", Destructive = false)]
    [Description("Switches to a branch. A GitHub branch that isn't here yet (e.g. \"origin/fix-login\" from list_branches) is checked out as a local branch that tracks it. If uncommitted changes would be overwritten it stops, unless stash=true: then they're stashed, and brought back on the branch." + NeedsLocal)]
    public Task<string> SwitchBranch(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("A local branch, or a remote one like \"origin/fix-login\".")] string branch,
        [Description("true: stash uncommitted changes, switch, and bring them back.")] bool stash = false,
        CancellationToken cancellationToken = default) =>
        Change(repository, "switch_branch", async info =>
        {
            var previous = await repositoryService.GetCurrentBranchAsync(info.Path, cancellationToken);
            var list = await branches.ListAsync(info.Path, cancellationToken);
            var local = list.Local.FirstOrDefault(item => item.Name == branch);
            var remote = local is null ? list.Remote.FirstOrDefault(item => item.Name == branch) : null;
            if (local is null && remote is null)
            {
                throw new AgentToolException($"There's no branch \"{branch}\" here or on GitHub (as of the last fetch). list_branches lists them.");
            }

            if (local?.IsCurrent == true)
            {
                throw new AgentToolException($"You're already on {branch}.");
            }

            var target = local?.Name ?? remote!.LocalName;
            var outcome = remote is not null
                ? await branches.CheckoutRemoteAsync(info.Path, remote, stash, cancellationToken)
                : await branches.SwitchAsync(info.Path, target, stash, cancellationToken);
            var summary = outcome switch
            {
                SwitchOutcome.NeedsStash => throw new AgentToolException(
                    $"Uncommitted changes would be overwritten by switching to {target}. Commit them, or call again with stash=true."),
                SwitchOutcome.StashConflict =>
                    $"Switched to {target}; the stashed changes clash with it, so they stayed in the stash (list_stashes)",
                _ => remote is not null ? $"Checked out {remote.Name} as {target} and switched to it" : $"Switched to {target}",
            };

            return (summary, previous is null ? null : async token =>
                await branches.SwitchAsync(info.Path, previous, stash: false, token) == SwitchOutcome.Done
                    ? null
                    : $"Couldn't switch back to {previous}: uncommitted changes would be overwritten.");
        }, subject: branch);

    [AgentCommand("branch rename", "Rename a local branch", Arguments = "branch new_name")]
    [McpServerTool(Name = "rename_branch", Destructive = false)]
    [Description("Renames a local branch. Its branch on GitHub, if it has one, keeps the old name and stays linked." + NeedsLocal)]
    public Task<string> RenameBranch(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("The branch's name now.")] string branch,
        [Description("Its new name.")] string new_name,
        CancellationToken cancellationToken = default) =>
        Change(repository, "rename_branch", async info =>
        {
            new_name = new_name.Trim();
            var local = await LocalBranchAsync(info.Path, branch, cancellationToken);
            if (await history.ValidateBranchNameAsync(info.Path, new_name, cancellationToken) is { } problem)
            {
                throw new AgentToolException(problem);
            }

            await branches.RenameAsync(info.Path, local.Name, new_name, cancellationToken);
            var onGitHub = local.Upstream is { } upstream && !local.UpstreamGone ? $" (on GitHub it's still {upstream})" : string.Empty;
            return ($"Renamed {local.Name} to {new_name}{onGitHub}", async token =>
            {
                if (await branches.GetTipAsync(info.Path, new_name, token) is null)
                {
                    return $"{new_name} isn't there anymore.";
                }

                if (await branches.GetTipAsync(info.Path, local.Name, token) is not null)
                {
                    return $"There's another branch called {local.Name} now.";
                }

                await branches.RenameAsync(info.Path, new_name, local.Name, token);
                return null;
            });
        }, subject: branch);

    [AgentCommand("branch delete", "Delete a local branch", Arguments = "branch")]
    [McpServerTool(Name = "delete_branch", Destructive = true)]
    [Description("Deletes a local branch (not the one you're on, nor one in a stack). Its branch on GitHub stays: delete_github_branch is for that. If it has commits that aren't merged or pushed it stops, unless force=true." + NeedsLocal)]
    public Task<string> DeleteBranch(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("The local branch.")] string branch,
        [Description("true: delete it even with commits that aren't anywhere else.")] bool force = false,
        CancellationToken cancellationToken = default) =>
        Change(repository, "delete_branch", async info =>
        {
            var local = await LocalBranchAsync(info.Path, branch, cancellationToken);
            if (local.IsCurrent)
            {
                throw new AgentToolException($"You're on {local.Name}; switch to another branch first.");
            }

            var parents = await branches.GetStackParentsAsync(info.Path, cancellationToken);
            if (parents.ContainsKey(local.Name))
            {
                throw new AgentToolException($"{local.Name} is in a stack; take it out with remove_from_stack first.");
            }

            if (parents.Where(entry => entry.Value == local.Name).Select(entry => entry.Key).ToList() is { Count: > 0 } above)
            {
                throw new AgentToolException($"{string.Join(", ", above)} {(above.Count == 1 ? "is" : "are")} stacked on {local.Name}, so it stays.");
            }

            var tip = await branches.GetTipAsync(info.Path, local.Name, cancellationToken);
            if (await branches.DeleteAsync(info.Path, local.Name, force, cancellationToken) == DeleteOutcome.NotMerged)
            {
                throw new AgentToolException($"{local.Name} has commits that aren't merged or pushed. If the user is fine with losing them, call again with force=true.");
            }

            return ($"Deleted {local.Name} ({tip![..7]})", async token =>
            {
                if (await branches.GetTipAsync(info.Path, local.Name, token) is not null)
                {
                    return $"There's a branch called {local.Name} again.";
                }

                await history.CreateBranchAsync(info.Path, local.Name, tip, switchToIt: false, token);
                if (local.Upstream is { } upstream && !local.UpstreamGone)
                {
                    // Only the link to GitHub: if that branch is gone since, this one is back all the same.
                    await git.RunAsync(info.Path, ["branch", $"--set-upstream-to={upstream}", local.Name], cancellationToken: token);
                }

                return null;
            });
        }, subject: branch);

    [AgentCommand("stash", "Put uncommitted changes aside")]
    [McpServerTool(Name = "stash", Destructive = false)]
    [Description("Puts uncommitted changes aside (new files too), leaving the working tree clean. Bring them back with pop_stash." + NeedsLocal)]
    public Task<string> Stash(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("Optional: what the stash is, to find it later."), CommandOption("message", Short = "m")] string? message = null,
        CancellationToken cancellationToken = default) =>
        Change(repository, "stash", async info =>
        {
            if (!await stashes.PushAsync(info.Path, message, cancellationToken: cancellationToken))
            {
                throw new AgentToolException("There are no changes to stash.");
            }

            var stash = (await stashes.ListAsync(info.Path, cancellationToken))[0];
            return ($"Stashed the changes{(string.IsNullOrWhiteSpace(message) ? string.Empty : $" as “{message.Trim()}”")}",
                token => BringBackAsync(info.Path, stash.Sha, token));
        });

    [AgentCommand("discard", "Throw away uncommitted changes (a backup is kept)", Arguments = "paths")]
    [McpServerTool(Name = "discard", Destructive = true)]
    [Description("Throws away uncommitted changes to files (staged and unstaged; new files are removed), like Discard in My Git. Pass paths from get_status, or all=true. A backup goes in the stash list, so the user can undo it from My Git's agent list." + NeedsLocal)]
    public Task<string> Discard(
        [Description(ToolText.RepositoryArgument)] string repository,
        [RepositoryPaths, Description("Paths relative to the repository, with forward slashes.")] string[]? paths = null,
        [Description("true: discard every change instead of paths.")] bool all = false,
        CancellationToken cancellationToken = default) =>
        Change(repository, "discard", async info =>
        {
            var status = await changes.GetStatusAsync(info.Path, cancellationToken);
            var changed = status.Staged.Concat(status.Unstaged).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            IReadOnlyCollection<string> chosen;
            if (all)
            {
                chosen = changed.Count > 0 ? changed : throw new AgentToolException("There are no changes to discard.");
            }
            else if (paths is null || paths.Length == 0)
            {
                throw new AgentToolException("Pass the files' paths (from get_status), or all=true.");
            }
            else if (paths.Where(file => !changed.Contains(file)).ToList() is { Count: > 0 } missing)
            {
                throw new AgentToolException($"{string.Join(", ", missing)} {(missing.Count == 1 ? "has" : "have")} no changes. get_status lists the files that do.");
            }
            else
            {
                chosen = paths.Distinct(StringComparer.Ordinal).ToList();
            }

            // The backup is the discard: stashing the files takes their changes out of the working tree.
            await stashes.PushAsync(info.Path, $"My Git: backup of what {caller.Agent.Name} discarded", all ? null : chosen, cancellationToken);
            var backup = (await stashes.ListAsync(info.Path, cancellationToken))[0];
            return ($"Discarded {Files(chosen)} (backup in the stash list)", token => BringBackAsync(info.Path, backup.Sha, token));
        });

    [AgentCommand("stash pop", "Bring a stash's changes back", Arguments = "index")]
    [McpServerTool(Name = "pop_stash", Destructive = false)]
    [Description("Brings a stash's changes back into the working tree and removes it from the list (kept if they clash). Default: the newest." + NeedsLocal)]
    public Task<string> PopStash(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("Which stash, from list_stashes (0 is the newest).")] int index = 0,
        CancellationToken cancellationToken = default) =>
        Change(repository, "pop_stash", async info =>
        {
            var all = await stashes.ListAsync(info.Path, cancellationToken);
            if (index < 0 || index >= all.Count)
            {
                throw new AgentToolException(all.Count == 0 ? "There are no stashes." : $"There's no stash {index}; list_stashes lists {all.Count}.");
            }

            var stash = all[index];
            return await stashes.ApplyAsync(info.Path, stash, remove: true, cancellationToken) switch
            {
                StashApplyOutcome.Done => ($"Brought back the stash “{stash.Message}”", null),
                StashApplyOutcome.Conflict =>
                    ($"Brought back the stash “{stash.Message}”, but it clashes with the files as they are now: get_status shows the conflicted files, the user can resolve them in My Git, and the stash was kept", null),
                _ => throw new AgentToolException("Files as they are now would be overwritten by it, so nothing changed. Commit or stash them first."),
            };
        });

    [McpServerTool(Name = "list_stashes", ReadOnly = true, Idempotent = true)]
    [Description("The stashes, newest first (index 0), with their message, the branch they came from and when.")]
    public async Task<IReadOnlyList<StashResult>> ListStashes(
        [Description(ToolText.RepositoryArgument)] string repository,
        CancellationToken cancellationToken = default)
    {
        caller.Require(AgentLevel.Read);
        var path = repositories.Resolve(repository);
        var all = await stashes.ListAsync(path, cancellationToken);
        return [.. all.Select((stash, index) => new StashResult(index, stash.Message, stash.Branch, stash.CreatedAt))];
    }

    // The level check, the log entry and git's errors (see AgentChanges), at "Read and local changes".
    private Task<string> Change(
        string repository,
        string tool,
        Func<RepositoryInfo, Task<(string Summary, Func<CancellationToken, Task<string?>>? Undo)>> run,
        string? subject = null) =>
        agentChanges.RunAsync(repository, tool, AgentLevel.Local, async info =>
        {
            var (summary, undo) = await run(info);
            return new ChangeDone(summary, undo);
        }, subject);

    private async Task<LocalBranch> LocalBranchAsync(string path, string branch, CancellationToken cancellationToken) =>
        (await branches.ListAsync(path, cancellationToken)).Local.FirstOrDefault(item => item.Name == branch.Trim())
        ?? throw new AgentToolException($"There's no local branch \"{branch}\". list_branches lists them.");

    // Stages or unstages some hunks of one file. They're named by header, not by number: if the file changed since the
    // agent read the diff, the header isn't there anymore and nothing happens, instead of the wrong hunk moving.
    private async Task<(string Summary, Func<CancellationToken, Task<string?>>? Undo)> MoveHunksAsync(
        string root, string[]? paths, string[] hunks, bool staged, CancellationToken cancellationToken)
    {
        if (paths is not [var path])
        {
            throw new AgentToolException("hunks go with exactly one path.");
        }

        var status = await changes.GetStatusAsync(root, cancellationToken);
        var change = (staged ? status.Staged : status.Unstaged).FirstOrDefault(item => item.Path == path)
            ?? throw new AgentToolException($"{path} has no {(staged ? "staged" : "unstaged")} changes. get_status lists the files that do.");
        if (!PartialChangesService.Supports(change))
        {
            throw new AgentToolException($"{path} is {change.Kind.ToString().ToLowerInvariant()}, so it goes whole: leave out hunks.");
        }

        var diff = await diffs.GetDiffAsync(root, change, staged, cancellationToken);
        var ranges = diff.Hunks.Select(hunk => HunkRange(hunk.Header)).ToList();
        var picked = new HashSet<DiffLineRef>();
        var chosen = hunks.Select(HunkRange).Distinct(StringComparer.Ordinal).ToList();
        foreach (var range in chosen)
        {
            var index = ranges.IndexOf(range);
            if (index < 0)
            {
                throw new AgentToolException($"{path} has no hunk \"{range}\" (anymore). Its hunks now: {string.Join(", ", ranges)}.");
            }

            picked.UnionWith(PatchBuilder.AllChanges(diff, index));
        }

        var before = await IndexEntryAsync(root, path, cancellationToken);
        if (staged)
        {
            await partial.UnstageAsync(root, change, diff, picked, cancellationToken);
        }
        else
        {
            await partial.StageAsync(root, change, diff, picked, cancellationToken);
        }

        var after = await IndexEntryAsync(root, path, cancellationToken);
        return ($"{(staged ? "Unstaged" : "Staged")} {Plural(chosen.Count, "hunk")} of {path}", async token =>
        {
            if (await IndexEntryAsync(root, path, token) != after)
            {
                return $"What's staged of {path} changed since, so it was left as it is.";
            }

            await git.RunCheckedAsync(
                root,
                before is null ? ["update-index", "--force-remove", "--", path] : ["update-index", "--add", "--cacheinfo", $"{before},{path}"],
                cancellationToken: token);
            return null;
        });
    }

    // "@@ -12,3 +12,4 @@ class Foo" → "@@ -12,3 +12,4 @@": git adds the line above the hunk for people to read.
    private static string HunkRange(string header)
    {
        header = header.Trim();
        var end = header.Length > 2 ? header.IndexOf("@@", 2, StringComparison.Ordinal) : -1;
        return end < 0 ? header : header[..(end + 2)];
    }

    // What's staged for a file, as "mode,id" (how update-index takes it), or null when git doesn't track it yet.
    private async Task<string?> IndexEntryAsync(string root, string path, CancellationToken cancellationToken)
    {
        var entry = (await git.LinesAsync(root, ["--literal-pathspecs", "ls-files", "--stage", "--", path], cancellationToken)).FirstOrDefault();
        return entry?.Split(' ', '\t') is [var mode, var id, ..] ? $"{mode},{id}" : null;
    }

    // The paths to stage or unstage: the ones asked for (each must have changes on that side), or all of them.
    private async Task<IReadOnlyCollection<string>> ChooseAsync(string path, string[]? paths, bool all, bool staged, CancellationToken cancellationToken)
    {
        var status = await changes.GetStatusAsync(path, cancellationToken);
        var side = staged ? status.Staged : status.Unstaged;
        var available = side.Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
        if (all)
        {
            return available.Count > 0
                ? available
                : throw new AgentToolException(staged ? "Nothing is staged." : "There are no changes to stage.");
        }

        if (paths is null || paths.Length == 0)
        {
            throw new AgentToolException("Pass the files' paths (from get_status), or all=true.");
        }

        // A folder stands for what changed in it ("." is all of it).
        var chosen = paths.SelectMany(file => file == "."
            ? available
            : available.Contains(file) ? [file] : available.Where(item => item.StartsWith(file.TrimEnd('/') + "/", StringComparison.Ordinal)).DefaultIfEmpty(file)).ToList();
        var missing = chosen.Where(file => !available.Contains(file)).ToList();
        if (missing.Count > 0)
        {
            throw new AgentToolException(
                $"{string.Join(", ", missing)} {(missing.Count == 1 ? "has" : "have")} no {(staged ? "staged" : "unstaged")} changes. get_status lists the files that do.");
        }

        return chosen.Distinct(StringComparer.Ordinal).ToList();
    }

    // Undo for stash and discard: pops that stash, wherever it is in the list now.
    private async Task<string?> BringBackAsync(string path, string sha, CancellationToken cancellationToken)
    {
        if ((await stashes.ListAsync(path, cancellationToken)).FirstOrDefault(entry => entry.Sha == sha) is not { } now)
        {
            return "That stash isn't there anymore.";
        }

        return await stashes.ApplyAsync(path, now, remove: true, cancellationToken) switch
        {
            StashApplyOutcome.Done => null,
            StashApplyOutcome.Conflict => "It clashed with the files as they are now; the stash was kept.",
            _ => "Files as they are now would be overwritten; the stash was kept.",
        };
    }

    private async Task<bool> IsHeadPushedAsync(string path, CancellationToken cancellationToken) =>
        await commits.GetHeadAsync(path, cancellationToken) is { } head
        && (await git.RunAsync(path, ["branch", "-r", "--contains", head], cancellationToken: cancellationToken)) is { Succeeded: true } result
        && result.OutputLines.Count > 0;
}

public sealed record StashResult(int Index, string Message, string Branch, DateTimeOffset Date);
