using System.Text;

namespace MyGit.Agents.Commands;

/// <summary>"mygit help" and "mygit help stack push", written from the commands themselves.</summary>
public static class CommandHelp
{
    /// <summary>The help these words ask for, or null when they're a command to run.</summary>
    public static string? For(IReadOnlyList<string> words)
    {
        if (words.Count == 0 || words[0] is "--help" or "-h" || (words.Count == 1 && words[0] == "help"))
        {
            return List();
        }

        if (words[0] != "help")
        {
            return null;
        }

        var asked = words.Skip(1).ToList();
        if (AgentCommand.Find(asked) is { } command && command.WordCount == asked.Count)
        {
            return Of(command);
        }

        var group = AgentCommand.All.Where(item => item.Name.StartsWith(asked[0] + " ", StringComparison.Ordinal)).ToList();
        return group.Count > 0
            ? Lines(group)
            : throw new CommandUsageException($"There's no command \"{string.Join(' ', asked)}\". \"mygit help\" lists them.");
    }

    /// <summary>One command: how it's written, what it does, and its options.</summary>
    public static string Of(AgentCommand command)
    {
        var text = new StringBuilder();
        text.Append(command.Usage).Append("\n\n").Append(command.Details).Append('\n');
        var parameters = command.Arguments.Concat(command.Options).ToList();
        if (parameters.Count > 0)
        {
            var names = parameters.Select(parameter => parameter.IsArgument
                ? $"<{parameter.Name}>"
                : parameter.Short is { } letter ? $"-{letter}, --{parameter.Name}" : $"--{parameter.Name}").ToList();
            var width = names.Max(name => name.Length);
            text.Append('\n');
            foreach (var (name, parameter) in names.Zip(parameters))
            {
                text.Append("  ").Append(name.PadRight(width)).Append("  ").Append(parameter.Description).Append('\n');
            }
        }

        return text.ToString();
    }

    private static string List() =>
        $"""
        mygit works in the repositories added to My Git, through the app: changes show there, with Undo,
        and the critical ones wait for the user's OK. Look with git (diff, log, show), change with mygit.

        {Lines(AgentCommand.All)}
        Every command works in the repository of the folder you're in.
          --repo <name>     another repository, by its name or path
          --json            the result as data
          --wait <seconds>  how long to wait for an answer
          mygit help <command>  what it does and its options
          mygit pair            ask the user to pair this agent with My Git

        When the user has to answer first, it says so and ends with 3. It goes ahead once they allow it:
          mygit wait <number>    how it went (waits a little for the answer)
          mygit cancel <number>  take it back while nobody answered

        Ends with 0 when it's done, 1 when it was refused or failed, 2 when it was written wrong,
        3 when it isn't done yet, 4 when My Git can't be reached.

        """.ReplaceLineEndings("\n");

    private static string Lines(IReadOnlyList<AgentCommand> commands)
    {
        var width = commands.Max(command => command.Name.Length);
        return string.Concat(commands.Select(command => $"  mygit {command.Name.PadRight(width)}  {command.Summary}\n"));
    }
}
