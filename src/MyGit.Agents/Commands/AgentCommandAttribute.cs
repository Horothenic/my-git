namespace MyGit.Agents.Commands;

/// <summary>
/// Makes a method something an agent can ask My Git to do, as words typed after "mygit": its parameters are the
/// arguments and options (see <see cref="AgentCommand"/>), and its Description the details in the help.
/// </summary>
/// <param name="name">One or two words, e.g. "stack push".</param>
/// <param name="summary">One line for the list of commands.</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AgentCommandAttribute(string name, string summary) : Attribute
{
    public string Name { get; } = name;

    public string Summary { get; } = summary;

    /// <summary>The parameters given without an option's name, in order, e.g. "branch new_name". A list takes all that's left.</summary>
    public string Arguments { get; set; } = string.Empty;
}

/// <summary>How a parameter is written, when it isn't just its name: "start_point" is --start-point.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class CommandOptionAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>One letter, e.g. "m" for -m.</summary>
    public string? Short { get; set; }

    /// <summary>The option turns it off: "stay" for a switch_to_it that's on by default.</summary>
    public bool TurnsOff { get; set; }
}

/// <summary>Files, given from the folder the command runs in (as git takes them), handed over relative to the repository.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class RepositoryPathsAttribute : Attribute;
