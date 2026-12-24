using System.ComponentModel;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using MyGit.Agents.Tools;

namespace MyGit.Agents.Commands;

/// <summary>
/// Something an agent can ask My Git to do, e.g. "stack push". The list comes from the methods marked with
/// <see cref="AgentCommandAttribute"/>, so a command, its options and its help are written in one place.
/// </summary>
public sealed class AgentCommand
{
    private readonly MethodInfo _method;

    private AgentCommand(MethodInfo method, AgentCommandAttribute command)
    {
        _method = method;
        Name = command.Name;
        Summary = command.Summary;
        Details = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? command.Summary;

        var arguments = command.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var given = method.GetParameters().Where(parameter => parameter.ParameterType != typeof(CancellationToken) && !IsRepository(parameter)).ToList();
        Arguments = [.. arguments.Select(name => new CommandParameter(given.Single(parameter => parameter.Name == name), isArgument: true))];
        Options = [.. given.Where(parameter => !arguments.Contains(parameter.Name)).Select(parameter => new CommandParameter(parameter, isArgument: false))];
        NeedsRepository = method.GetParameters().Any(IsRepository);
    }

    /// <summary>Every command, in the order the help lists them.</summary>
    public static IReadOnlyList<AgentCommand> All { get; } =
        [.. new[] { typeof(ReadTools), typeof(WriteTools), typeof(OutwardTools), typeof(StackTools), typeof(OperationTools) }
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(method => (Method: method, Command: method.GetCustomAttribute<AgentCommandAttribute>()))
            .Where(item => item.Command is not null)
            .Select(item => new AgentCommand(item.Method, item.Command!))];

    public string Name { get; }

    public string Summary { get; }

    public string Details { get; }

    /// <summary>Given by their place, in this order.</summary>
    public IReadOnlyList<CommandParameter> Arguments { get; }

    public IReadOnlyList<CommandParameter> Options { get; }

    /// <summary>False for the ones about My Git itself, like the list of repositories.</summary>
    public bool NeedsRepository { get; }

    /// <summary>The method that does it, "RenameBranch".</summary>
    internal string Method => _method.Name;

    /// <summary>"mygit branch rename &lt;branch&gt; &lt;new-name&gt;".</summary>
    public string Usage => string.Join(' ', new[] { "mygit", Name }.Concat(Arguments.Concat(Options).Select(parameter => parameter.Usage)));

    /// <summary>The command these words start with: "stash pop" before "stash". Null when there's none.</summary>
    public static AgentCommand? Find(IReadOnlyList<string> words) =>
        All.Where(command => command.WordCount <= words.Count && command.Name == string.Join(' ', words.Take(command.WordCount)))
            .MaxBy(command => command.WordCount);

    /// <summary>How many words its name has.</summary>
    public int WordCount => Name.Count(character => character == ' ') + 1;

    /// <summary>Runs it. Returns what the method returns: a line about what changed, or a result to show.</summary>
    /// <param name="services">One call's services (who is calling, and what the command works with).</param>
    /// <param name="values">What was typed for each parameter; the ones left out keep their defaults.</param>
    /// <param name="toRepositoryPath">Turns a file as typed into one relative to the repository.</param>
    public async Task<object> RunAsync(
        IServiceProvider services,
        string? repository,
        IReadOnlyDictionary<CommandParameter, IReadOnlyList<string>> values,
        Func<string, string> toRepositoryPath,
        CancellationToken cancellationToken)
    {
        var typed = Arguments.Concat(Options).ToDictionary(parameter => parameter.Info.Name!, StringComparer.Ordinal);
        var arguments = _method.GetParameters().Select(parameter =>
        {
            if (parameter.ParameterType == typeof(CancellationToken))
            {
                return cancellationToken;
            }

            if (IsRepository(parameter))
            {
                return repository ?? throw new InvalidOperationException($"{Name} needs a repository.");
            }

            var known = typed[parameter.Name!];
            if (!values.TryGetValue(known, out var given))
            {
                return known.IsRequired ? throw new CommandUsageException($"{known.Usage} is missing. Usage: {Usage}") : parameter.DefaultValue;
            }

            return known.Convert(known.IsPath ? [.. given.Select(toRepositoryPath)] : given);
        }).ToArray();

        var target = ActivatorUtilities.CreateInstance(services, _method.DeclaringType!);
        var running = (Task)_method.Invoke(target, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null)!;
        await running;
        return running.GetType().GetProperty(nameof(Task<object>.Result))!.GetValue(running)!;
    }

    private static bool IsRepository(ParameterInfo parameter) => parameter.Name == "repository";
}
