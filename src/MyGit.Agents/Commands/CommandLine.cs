using System.Globalization;

namespace MyGit.Agents.Commands;

/// <summary>
/// A command as typed after "mygit", taken apart: "stage a.txt --repo my-git --json". Options can be written
/// "--name value" or "--name=value", anywhere after the command; "--" ends them (for a file that starts with a dash).
/// </summary>
public sealed class CommandLine
{
    private CommandLine(AgentCommand command)
    {
        Command = command;
    }

    public AgentCommand Command { get; }

    /// <summary>What was typed for each parameter.</summary>
    public IReadOnlyDictionary<CommandParameter, IReadOnlyList<string>> Values => _values;

    /// <summary>--repo: a name or path, instead of the folder the command runs in.</summary>
    public string? Repository { get; private set; }

    /// <summary>--json: the result as data, for scripts.</summary>
    public bool Json { get; private set; }

    /// <summary>--help after the command.</summary>
    public bool Help { get; private set; }

    /// <summary>--wait: how long to wait for the answer before saying it isn't there yet.</summary>
    public TimeSpan? Wait { get; private set; }

    private readonly Dictionary<CommandParameter, IReadOnlyList<string>> _values = [];

    public static CommandLine Parse(IReadOnlyList<string> words)
    {
        var command = AgentCommand.Find(words) ?? throw new CommandUsageException(NotFound(words));
        var line = new CommandLine(command);
        var places = new List<string>();
        var optionsEnded = false;
        for (var index = command.WordCount; index < words.Count; index++)
        {
            var word = words[index];
            if (optionsEnded || word.Length < 2 || word[0] != '-')
            {
                places.Add(word);
                continue;
            }

            if (word == "--")
            {
                optionsEnded = true;
                continue;
            }

            var equals = word.IndexOf('=');
            var name = equals < 0 ? word : word[..equals];
            var value = equals < 0 ? null : word[(equals + 1)..];
            string Value() => value ?? (++index < words.Count ? words[index] : throw new CommandUsageException($"{name} needs a value. Usage: {command.Usage}"));

            switch (name)
            {
                case "--help" or "-h":
                    line.Help = true;
                    continue;
                case "--json":
                    line.Json = true;
                    continue;
                case "--repo":
                    line.Repository = Value();
                    continue;
                case "--wait":
                    line.Wait = Seconds(Value());
                    continue;
            }

            var option = command.Options.FirstOrDefault(known => name == $"--{known.Name}" || (known.Short is { } letter && name == $"-{letter}"))
                ?? throw new CommandUsageException($"mygit {command.Name} has no {name}. Usage: {command.Usage}");
            line.Add(option, option.IsSwitch ? value ?? "true" : Value());
        }

        line.Place(places);
        return line;
    }

    // Arguments go by their place; a list (always the last one) takes the rest.
    private void Place(List<string> places)
    {
        var next = 0;
        foreach (var argument in Command.Arguments)
        {
            while (next < places.Count)
            {
                Add(argument, places[next++]);
                if (!argument.IsList)
                {
                    break;
                }
            }
        }

        if (next < places.Count)
        {
            throw new CommandUsageException($"\"{places[next]}\" is one too many. Usage: {Command.Usage}");
        }
    }

    private void Add(CommandParameter parameter, string value) =>
        _values[parameter] = _values.TryGetValue(parameter, out var before) ? [.. before, value] : [value];

    private static TimeSpan Seconds(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds <= 3600
            ? TimeSpan.FromSeconds(seconds)
            : throw new CommandUsageException("--wait is a number of seconds, up to 3600.");

    private static string NotFound(IReadOnlyList<string> words)
    {
        var group = words.Count == 0 ? [] : AgentCommand.All.Where(command => command.Name.StartsWith(words[0] + " ", StringComparison.Ordinal)).ToList();
        return group.Count > 0
            ? $"Say what to do: {string.Join(", ", group.Select(command => $"mygit {command.Name}"))}."
            : $"There's no command \"{(words.Count == 0 ? string.Empty : words[0])}\". \"mygit help\" lists them.";
    }
}
