using MyGit.Core.Repositories;

namespace MyGit.Agents;

/// <summary>
/// The repositories agents can reach: only the ones added to My Git. A tool's <c>repository</c> argument is a name from
/// list_repositories or a path, so an agent can't point git at any other folder.
/// </summary>
public sealed class AgentRepositories
{
    private readonly Func<IReadOnlyList<RepositoryInfo>> _repositories;

    public AgentRepositories(Func<IReadOnlyList<RepositoryInfo>> repositories)
    {
        _repositories = repositories;
    }

    public IReadOnlyList<RepositoryInfo> All => _repositories();

    /// <summary>The repository's path, or an error naming the ones there are.</summary>
    public string Resolve(string repository) => Find(repository).Path;

    /// <summary>The repository as added to My Git (its name and path), or an error naming the ones there are.</summary>
    public RepositoryInfo Find(string repository)
    {
        var all = All;
        var named = all.Where(info => string.Equals(info.Name, repository, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 1)
        {
            throw new AgentToolException(
                $"{named.Count} repositories in My Git are called \"{repository}\". Pass the path instead: {string.Join(", ", named.Select(info => info.Path))}.");
        }

        var match = named.FirstOrDefault() ?? all.FirstOrDefault(info => SamePath(info.Path, repository));
        if (match is null)
        {
            var names = all.Count == 0 ? "none have been added" : string.Join(", ", all.Select(info => info.Name));
            throw new AgentToolException($"\"{repository}\" isn't one of the repositories in My Git ({names}). Use list_repositories.");
        }

        return match;
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            static string Normal(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(Normal(a), Normal(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
