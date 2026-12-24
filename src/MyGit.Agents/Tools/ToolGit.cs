using System.Globalization;
using MyGit.Core.Git;
using MyGit.Core.Repositories;
using MyGit.Core.Stacks;

namespace MyGit.Agents.Tools;

/// <summary>Small git questions several tools ask.</summary>
internal static class ToolGit
{
    /// <summary>The command's output lines; none when it fails (e.g. a branch that isn't there).</summary>
    public static async Task<IReadOnlyList<string>> LinesAsync(this IGitRunner git, string path, string[] arguments, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(path, arguments, cancellationToken: cancellationToken);
        return result.Succeeded ? result.OutputLines : [];
    }

    /// <summary>How many commits a range like "main..HEAD" has; 0 when it can't be read.</summary>
    public static async Task<int> CountAsync(this IGitRunner git, string path, string range, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(path, ["rev-list", "--count", range], cancellationToken: cancellationToken);
        return result.Succeeded && int.TryParse(result.StandardOutput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 0;
    }

    /// <summary>The stack <paramref name="branch"/> (default: the current branch) is in, or an error that says so.</summary>
    public static async Task<Stack> FindStackAsync(
        this StackService stacks, RepositoryService repositories, string path, string? branch, CancellationToken cancellationToken)
    {
        var name = string.IsNullOrWhiteSpace(branch)
            ? await repositories.GetCurrentBranchAsync(path, cancellationToken) ?? throw new AgentToolException("You're not on a branch; pass the branch.")
            : branch.Trim();
        return (await stacks.GetStacksAsync(path, cancellationToken)).FirstOrDefault(stack => stack.Contains(name))
            ?? throw new AgentToolException($"{name} isn't in a stack. mygit stack list shows the stacks.");
    }
}
