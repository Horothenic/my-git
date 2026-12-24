using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Core.Repositories;

namespace MyGit.App.ViewModels;

/// <summary>
/// One row in the repository dropdown.
/// </summary>
public sealed partial class RepositoryItemViewModel : ObservableObject
{
    private readonly Action<RepositoryItemViewModel> _open;
    private readonly Action<RepositoryItemViewModel> _remove;
    private readonly Action<RepositoryItemViewModel> _showInFiles;

    public RepositoryItemViewModel(
        RepositoryInfo info,
        Action<RepositoryItemViewModel> open,
        Action<RepositoryItemViewModel> remove,
        Action<RepositoryItemViewModel> showInFiles)
    {
        Info = info;
        _open = open;
        _remove = remove;
        _showInFiles = showInFiles;
    }

    public RepositoryInfo Info { get; }

    public string Name => Info.Name;

    public string Path => Info.Path;

    /// <summary>True when the folder was moved or deleted outside the app.</summary>
    public bool IsMissing => !Directory.Exists(Info.Path);

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    /// <summary>Highlighted in the popup (↑ ↓, Enter opens it).</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>"Ctrl+1"… for the first nine, else empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcut))]
    public partial string ShortcutText { get; set; } = string.Empty;

    public bool HasShortcut => ShortcutText.Length > 0;

    [RelayCommand]
    private void Open() => _open(this);

    [RelayCommand]
    private void Remove() => _remove(this);

    [RelayCommand]
    private void ShowInExplorer()
    {
        if (!IsMissing)
        {
            _showInFiles(this);
        }
    }
}
