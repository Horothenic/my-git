using System.Text.Json;

namespace MyGit.Core.Repositories;

/// <summary>
/// Remembers the list of repositories in a JSON file
/// (by default %APPDATA%\MyGit\repositories.json).
/// </summary>
public sealed class RepositoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly List<RepositoryInfo> _repositories = [];

    public RepositoryStore(string filePath)
    {
        _filePath = filePath;
        Load();
    }

    public static string DefaultFilePath => Platform.AppPaths.DataFile("repositories.json");

    public IReadOnlyList<RepositoryInfo> Repositories => _repositories;

    /// <summary>Adds a repository at the end of the list (the order is yours: it sets Ctrl+1…9). False if it's already listed.</summary>
    public bool Add(RepositoryInfo repository)
    {
        if (Contains(repository.Path))
        {
            return false;
        }

        _repositories.Add(repository);
        Save();
        return true;
    }

    /// <summary>Moves a repository to <paramref name="index"/> in the list (clamped), keeping the rest in order.</summary>
    public void Move(string path, int index)
    {
        var from = _repositories.FindIndex(r => SamePath(r.Path, path));
        if (from < 0)
        {
            return;
        }

        var repository = _repositories[from];
        _repositories.RemoveAt(from);
        _repositories.Insert(Math.Clamp(index, 0, _repositories.Count), repository);
        Save();
    }

    public bool Remove(string path)
    {
        var removed = _repositories.RemoveAll(r => SamePath(r.Path, path)) > 0;

        if (removed)
        {
            Save();
        }

        return removed;
    }

    public bool Contains(string path) => _repositories.Any(r => SamePath(r.Path, path));

    private void Load()
    {
        if (!File.Exists(_filePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<List<RepositoryInfo>>(json, JsonOptions);

            if (loaded is not null)
            {
                _repositories.AddRange(loaded);
            }
        }
        catch (JsonException)
        {
            // Keep the damaged file so the list can be recovered by hand, then start empty.
            File.Copy(_filePath, BackupFilePath, overwrite: true);
        }
    }

    /// <summary>Where a damaged repository list is copied before starting with an empty one.</summary>
    public string BackupFilePath => _filePath + ".bak";

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_repositories, JsonOptions));
    }

    // Windows paths are case-insensitive.
    private static bool SamePath(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd('\\', '/'),
            Path.GetFullPath(b).TrimEnd('\\', '/'),
            StringComparison.OrdinalIgnoreCase);
}
