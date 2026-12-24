using Avalonia.Threading;
using MyGit.Agents;
using MyGit.App.ViewModels.Stacks;
using MyGit.Core.Sync;

namespace MyGit.App.ViewModels;

/// <summary>
/// An agent's change shows where yours would, while it runs: its push spins the push button, its stack push says
/// "Pushing…" on Push stack, its commit says "Committing…". So you can watch what it does. While an approval card
/// waits for you, nothing shows as running (it hasn't started).
/// </summary>
public sealed partial class MainWindowViewModel
{
    private readonly List<AgentWork> _agentWorks = [];

    // An agent's switch is halfway: a refresh now would read git mid-switch (the one after it reads it all).
    private int _agentSwitching;

    private void WatchAgentWork(Services.AgentHost host)
    {
        host.Activity.WorkStarted += work => Dispatcher.UIThread.Post(() => OnAgentWork(work, started: true));
        host.Activity.WorkEnded += work => Dispatcher.UIThread.Post(() => OnAgentWork(work, started: false));
        AgentApprovals.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AgentApprovals.HasCards))
            {
                ShowAgentWork();
            }
        };
    }

    private void OnAgentWork(AgentWork work, bool started)
    {
        if (started)
        {
            _agentWorks.Add(work);
            if (work.Tool == "switch_branch" && IsHere(work) && work.Subject is { } target)
            {
                _agentSwitching++;
                ShowBranch(target.StartsWith("origin/", StringComparison.Ordinal) ? target["origin/".Length..] : target);
            }
        }
        else
        {
            _agentWorks.RemoveAll(running => running.Id == work.Id);
            if (work.Tool == "switch_branch" && IsHere(work) && _agentSwitching > 0)
            {
                _agentSwitching--; // the refresh after its log entry shows where it ended up (back where it was, if it failed)
            }
        }

        ShowAgentWork();
    }

    private bool IsHere(AgentWork work) =>
        CurrentRepository is { } repository && string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository.Path)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(work.RepositoryPath)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // Puts every running agent change (in this repository) where it shows; nothing while a card asks first.
    private void ShowAgentWork()
    {
        var shown = AgentApprovals.Cards.Count > 0 ? [] : _agentWorks.Where(IsHere).ToList();
        AgentWork? Running(params string[] tools) => shown.LastOrDefault(work => tools.Contains(work.Tool));

        Sync.ShowAgentWork(Running("push", "pull", "fetch")?.Tool switch
        {
            "push" => SyncOperation.Push,
            "pull" => SyncOperation.Pull,
            "fetch" => SyncOperation.Fetch,
            _ => SyncOperation.None,
        });

        var stack = Running("push_stack", "restack", "sync_stack", "create_stack_pull_requests", "merge_stack");
        Stacks.ShowAgentWork(
            stack?.Tool switch
            {
                "push_stack" => StackWork.Pushing,
                "restack" => StackWork.Restacking,
                "sync_stack" => StackWork.Syncing,
                "create_stack_pull_requests" => StackWork.UpdatingPullRequests,
                "merge_stack" => StackWork.Merging,
                _ => StackWork.None,
            },
            stack?.Subject,
            stack?.Agent.Name);

        PullRequests.ShowAgentWork(Running("create_pull_request", "merge_pull_request") is not null);
        Changes.ShowAgentCommitting(Running("commit") is not null);
        Branches.ShowAgentDeleting(Running("delete_github_branch")?.Subject);
    }
}
