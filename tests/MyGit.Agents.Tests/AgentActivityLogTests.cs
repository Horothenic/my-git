using MyGit.Core.Tests;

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
    public async Task Is_still_there_the_next_time_but_cant_be_undone_anymore()
    {
        var folder = TempRepository.CreateEmptyFolder();
        try
        {
            var file = Path.Combine(folder, "agent-activity.json");
            var log = new AgentActivityLog(file);
            log.Add(Agent, "repo", "stage", "Staged a.txt", undo: _ => Task.FromResult<string?>(null));
            log.Add(Agent, "repo", "commit", "Tried commit", "Nothing is staged.");
            Assert.Null(await log.Entries[1].UndoAsync());
            log.Add(Agent, "repo", "stash", "Stashed", undo: _ => Task.FromResult<string?>(null));

            var again = new AgentActivityLog(file).Entries;

            Assert.Equal(["Stashed", "Tried commit", "Staged a.txt"], again.Select(entry => entry.Summary));
            Assert.Equal([false, false, true], again.Select(entry => entry.WasUndone));
            Assert.All(again, entry => Assert.False(entry.CanUndo));
            Assert.Equal(("agent", "Nothing is staged."), (again[1].Agent.Name, again[1].Error));
            Assert.DoesNotContain("hash", await File.ReadAllTextAsync(file));

            await File.WriteAllTextAsync(file, "{ damaged");
            Assert.Empty(new AgentActivityLog(file).Entries);
        }
        finally
        {
            TempRepository.DeleteFolder(folder);
        }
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
