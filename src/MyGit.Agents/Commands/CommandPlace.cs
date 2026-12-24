using MyGit.Core.Repositories;

namespace MyGit.Agents.Commands;

/// <summary>Where a command runs: a repository in My Git, and the folder files are written from.</summary>
public sealed class CommandPlace
{
    private readonly string _folder;

    private CommandPlace(RepositoryInfo repository, string folder)
    {
        Repository = repository;
        _folder = folder;
    }

    public RepositoryInfo Repository { get; }

    /// <summary>
    /// The repository asked for with --repo, or the one the folder is in. A folder in another working copy (a git
    /// worktree, a repository inside this one) isn't this repository: changing this one from there would be a surprise.
    /// </summary>
    public static CommandPlace Find(AgentRepositories repositories, string? asked, string? folder)
    {
        if (!string.IsNullOrWhiteSpace(asked))
        {
            var named = repositories.Find(asked);
            return new CommandPlace(named, named.Path);
        }

        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
        {
            throw new CommandUsageException("Say which repository: --repo <name>. \"mygit repos\" lists them.");
        }

        var root = new DirectoryInfo(folder);
        while (root is not null && !Path.Exists(Path.Combine(root.FullName, ".git")))
        {
            root = root.Parent;
        }

        if (root is null)
        {
            throw new CommandUsageException($"{folder} isn't in a git repository. Go to one, or say which with --repo <name> (\"mygit repos\" lists them).");
        }

        var found = repositories.All.FirstOrDefault(repository => SamePlace(repository.Path, root.FullName))
            ?? throw new AgentToolException(
                $"{root.FullName} isn't one of the folders in My Git, so nothing was done. The user can add it there. \"mygit repos\" lists the ones there are; --repo <name> works in one of those instead of here.");
        return new CommandPlace(found, Path.Combine(found.Path, Path.GetRelativePath(root.FullName, folder)));
    }

    /// <summary>A file as typed (from the folder), relative to the repository and with forward slashes, as git lists it.</summary>
    public string ToRepositoryPath(string file)
    {
        var path = Path.GetRelativePath(Repository.Path, Path.GetFullPath(Path.Combine(_folder, file))).Replace('\\', '/');
        return path == ".." || path.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(path)
            ? throw new CommandUsageException($"{file} is outside {Repository.Name}.")
            : path;
    }

    /// <summary>The other way around: a file git lists, as it's typed from the folder.</summary>
    public string ToTyped(string path) => Path.GetRelativePath(_folder, Path.Combine(Repository.Path, path)).Replace('\\', '/');

    private static bool SamePlace(string a, string b) =>
        string.Equals(Plain(a), Plain(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    // On a Mac /tmp and /var are links into /private: a folder can come either way.
    private static string Plain(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsMacOS() && full.StartsWith("/private/", StringComparison.Ordinal) ? full["/private".Length..] : full;
    }
}
