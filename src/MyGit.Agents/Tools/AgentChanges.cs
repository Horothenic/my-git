using MyGit.Core.Changes;
using MyGit.Core.Git;
using MyGit.Core.Repositories;

namespace MyGit.Agents.Tools;

/// <summary>What a change tool returns: the line for the log and the agent, and how to undo it (null: it can't be).</summary>
public sealed record ChangeDone(string Summary, Func<CancellationToken, Task<string?>>? Undo = null);

/// <summary>
/// Every change goes through here: the level check, the activity log entry (done or refused), and git's errors turned
/// into messages for the agent. While it runs, the log says so (<see cref="AgentActivityLog.WorkStarted"/>), so My Git
/// shows it as if the user had pressed the button.
/// </summary>
public sealed class AgentChanges(AgentCaller caller, AgentRepositories repositories, AgentActivityLog activity)
{
    /// <param name="subject">What it's about, when the tool names it (a branch): the window shows the work there.</param>
    public async Task<string> RunAsync(string repository, string tool, AgentLevel level, Func<RepositoryInfo, Task<ChangeDone>> run, string? subject = null)
    {
        var agent = caller.Agent;
        var info = repositories.Find(repository);
        try
        {
            caller.Require(level);
            ChangeDone done;
            var work = activity.Begin(agent, info.Path, tool, subject);
            try
            {
                done = await run(info);
            }
            finally
            {
                activity.End(work); // before the entry below, so the window stops showing it before it refreshes
            }

            activity.Add(agent, info.Name, tool, done.Summary, undo: done.Undo);
            return done.Summary + ".";
        }
        catch (Exception exception) when (exception is AgentToolException or GitCommandException or InvalidOperationException or StaleDiffException)
        {
            activity.Add(agent, info.Name, tool, $"Tried {tool.Replace('_', ' ')}", exception.Message);
            throw exception as AgentToolException ?? new AgentToolException(exception.Message);
        }
    }
}
