using System.ComponentModel;
using System.Globalization;
using System.Reflection;

namespace MyGit.Agents.Commands;

/// <summary>One argument or option of a command.</summary>
public sealed class CommandParameter
{
    internal CommandParameter(ParameterInfo parameter, bool isArgument)
    {
        Info = parameter;
        IsArgument = isArgument;
        var option = parameter.GetCustomAttribute<CommandOptionAttribute>();
        Name = option?.Name ?? parameter.Name!.Replace('_', '-');
        Short = option?.Short;
        TurnsOff = option?.TurnsOff ?? false;
        Description = parameter.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty;
        IsPath = parameter.GetCustomAttribute<RepositoryPathsAttribute>() is not null;
        IsList = parameter.ParameterType == typeof(string[]);
        IsSwitch = parameter.ParameterType == typeof(bool);
        IsRequired = !parameter.HasDefaultValue;
    }

    internal ParameterInfo Info { get; }

    /// <summary>As it's written: "new-name" for new_name.</summary>
    public string Name { get; }

    public string? Short { get; }

    public string Description { get; }

    /// <summary>Given by its place, not by a name.</summary>
    public bool IsArgument { get; }

    public bool IsRequired { get; }

    /// <summary>Can be given more than once.</summary>
    public bool IsList { get; }

    /// <summary>On or off: takes no value.</summary>
    public bool IsSwitch { get; }

    internal bool TurnsOff { get; }

    internal bool IsPath { get; }

    /// <summary>In a usage line: "&lt;branch&gt;", "[&lt;paths&gt;...]", "[--force]", "[--mode &lt;mode&gt;]".</summary>
    public string Usage
    {
        get
        {
            var written = IsArgument ? $"<{Name}>{Dots}" : IsSwitch ? $"--{Name}" : $"--{Name} <{Value}>{Dots}";
            return IsRequired ? written : $"[{written}]";
        }
    }

    private string Dots => IsList ? "..." : string.Empty;

    private string Value => Info.ParameterType == typeof(int) || Info.ParameterType == typeof(int?) ? "number" : "value";

    /// <summary>What was typed, as the method takes it.</summary>
    internal object? Convert(IReadOnlyList<string> values)
    {
        if (IsList)
        {
            return values.ToArray();
        }

        var value = values[^1];
        if (IsSwitch)
        {
            var on = value switch
            {
                "true" => true,
                "false" => false,
                _ => throw new CommandUsageException($"--{Name} is on or off: leave out \"{value}\"."),
            };
            return on != TurnsOff;
        }

        if (Info.ParameterType == typeof(string))
        {
            return value;
        }

        // "#12" is how GitHub writes a pull request.
        return int.TryParse(value.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new CommandUsageException($"\"{value}\" isn't a number ({(IsArgument ? $"<{Name}>" : $"--{Name}")}).");
    }
}
