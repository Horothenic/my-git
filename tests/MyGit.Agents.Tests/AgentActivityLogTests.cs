namespace MyGit.Agents.Tests;

public sealed class AgentActivityLogTests
{
    private static readonly PairedAgent Agent = new("id", "agent", AgentLevel.Local, "hash", DateTimeOffset.Now);

    [Fact]
    public void Keeps_the_newest_200_newest_first()
    {
        var log = new AgentActivityLog();

        for (var i = 1; i <= AgentActivityLog.Capacity + 5; i++)
        {
            log.Add(Agent, "repo", "stage", $"change {i}");
        }

        Assert.Equal(AgentActivityLog.Capacity, log.Entries.Count);
        Assert.Equal("change 205", log.Entries[0].Summary);
        Assert.Equal("change 6", log.Entries[^1].Summary);
    }

    [Fact]
    public async Task A_refused_change_has_nothing_to_undo_and_a_failed_undo_can_be_tried_again()
    {
        var log = new AgentActivityLog();
        var refused = log.Add(Agent, "repo", "commit", "Tried commit", "Nothing is staged.", _ => Task.FromResult<string?>(null));
        var attempts = 0;
        var flaky = log.Add(Agent, "repo", "switch_branch", "Switched to x", undo: _ => Task.FromResult(++attempts == 1 ? "busy" : null));
        var added = new List<string>();
        log.Added += entry => added.Add(entry.Summary);

        log.Add(Agent, "repo", "stash", "Stashed");

        Assert.False(refused.CanUndo);
        Assert.False(refused.Succeeded);
        Assert.Equal("busy", await flaky.UndoAsync());
        Assert.True(flaky.CanUndo);
        Assert.Null(await flaky.UndoAsync());
        Assert.True(flaky.WasUndone);
        Assert.Equal(["Stashed"], added);
    }
}
