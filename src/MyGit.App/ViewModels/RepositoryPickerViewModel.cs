using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Services;
using MyGit.Core.Repositories;

namespace MyGit.App.ViewModels;

/// <summary>
/// The repositories popup (the Repository button, Ctrl+R): search, open, add, remove, and reorder them. The order
/// is yours: the first nine open with Ctrl+1…9.
/// </summary>
public sealed partial class RepositoryPickerViewModel : ObservableObject
{
    private readonly RepositoryStore _store;
    private readonly RepositoryService _repositoryService;
    private readonly IFolderPicker _folderPicker;
    private readonly List<RepositoryItemViewModel> _allItems = [];

    public RepositoryPickerViewModel(
        RepositoryStore store,
        RepositoryService repositoryService,
        IFolderPicker folderPicker)
    {
        _store = store;
        _repositoryService = repositoryService;
        _folderPicker = folderPicker;

        Reload();
    }

    /// <summary>Raised when the user picks a repository to open.</summary>
    public event Action<RepositoryItemViewModel>? RepositoryOpened;

    /// <summary>Raised when the open repository was removed from the list.</summary>
    public event Action? CurrentRepositoryRemoved;

    /// <summary>Raised when the dropdown should close (after opening or adding).</summary>
    public event Action? CloseRequested;

    /// <summary>Raised with a message the main window should show to the user.</summary>
    public event Action<string>? MessageRaised;

    /// <summary>Raised with a repository's folder, to show it in Explorer (Finder on a Mac).</summary>
    public event Action<string>? ShowInFilesRequested;

    /// <summary>The rows shown, after applying <see cref="FilterText"/>.</summary>
    public ObservableCollection<RepositoryItemViewModel> Items { get; } = [];

    public bool HasRepositories => _allItems.Count > 0;

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    /// <summary>The popup is showing.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>The highlighted row (↑ ↓ move it, Enter opens it, Alt+↑ ↓ move it in the list).</summary>
    public RepositoryItemViewModel? SelectedItem => Items.FirstOrDefault(item => item.IsSelected);

    /// <summary>Reordering only makes sense on the whole list, not a filtered one.</summary>
    public bool CanReorder => FilterText.Length == 0;

    [RelayCommand]
    private void OpenPicker()
    {
        FilterText = string.Empty;
        Select(_allItems.FirstOrDefault(item => item.IsCurrent) ?? Items.FirstOrDefault());
        IsOpen = true;
    }

    [RelayCommand]
    private void ClosePicker() => IsOpen = false;

    /// <summary>Ctrl+1…9: opens the n-th repository of the list.</summary>
    public void OpenNumber(int number)
    {
        if (number >= 1 && number <= _allItems.Count)
        {
            Open(_allItems[number - 1]);
        }
    }

    public void Select(RepositoryItemViewModel? item)
    {
        foreach (var each in _allItems)
        {
            each.IsSelected = ReferenceEquals(each, item);
        }

        OnPropertyChanged(nameof(SelectedItem));
    }

    /// <summary>↑ ↓ in the popup; returns the row now highlighted.</summary>
    public RepositoryItemViewModel? MoveSelection(int step)
    {
        if (Items.Count == 0)
        {
            return null;
        }

        var index = SelectedItem is { } current ? Items.IndexOf(current) : -1;
        var next = Items[Math.Clamp(index + step, 0, Items.Count - 1)];
        Select(next);
        return next;
    }

    /// <summary>Enter: opens the highlighted repository.</summary>
    public void OpenSelected()
    {
        if (SelectedItem is { } item)
        {
            Open(item);
        }
    }

    /// <summary>Alt+↑ ↓ or a drag: moves a repository up or down the list (its Ctrl+number changes with it).</summary>
    public void MoveTo(RepositoryItemViewModel item, int index)
    {
        if (!CanReorder)
        {
            return;
        }

        _store.Move(item.Path, index);
        Reload();
        Select(Find(item.Path));
    }

    public void MoveBy(RepositoryItemViewModel item, int step)
    {
        var index = _allItems.FindIndex(each => string.Equals(each.Path, item.Path, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            MoveTo(item, index + step);
        }
    }

    public RepositoryItemViewModel? Find(string path) =>
        _allItems.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));

    public void MarkCurrent(RepositoryItemViewModel? current)
    {
        foreach (var item in _allItems)
        {
            item.IsCurrent = item == current;
        }
    }

    [RelayCommand]
    private async Task AddLocalAsync()
    {
        var folder = await _folderPicker.PickFolderAsync("Add a local repository");

        if (folder is null)
        {
            return;
        }

        var root = await _repositoryService.FindRootAsync(folder);

        if (root is null)
        {
            MessageRaised?.Invoke($"\"{folder}\" isn't a git repository.");
            return;
        }

        AddAndOpen(root);
    }

    /// <summary>Adds a repository (if it isn't listed yet) and opens it.</summary>
    public void AddAndOpen(string root)
    {
        _store.Add(RepositoryInfo.FromPath(root));
        Reload();

        var added = Find(root);
        if (added is not null)
        {
            Open(added);
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        ApplyFilter();
        OnPropertyChanged(nameof(CanReorder));
        if (SelectedItem is null)
        {
            Select(Items.FirstOrDefault());
        }
    }

    private void Open(RepositoryItemViewModel item)
    {
        if (item.IsMissing)
        {
            MessageRaised?.Invoke($"\"{item.Path}\" no longer exists. Remove it from the list, or restore the folder.");
            return;
        }

        IsOpen = false;
        CloseRequested?.Invoke();
        RepositoryOpened?.Invoke(item);
    }

    private void Remove(RepositoryItemViewModel item)
    {
        var wasCurrent = item.IsCurrent;

        _store.Remove(item.Path);
        Reload();

        if (wasCurrent)
        {
            CurrentRepositoryRemoved?.Invoke();
        }
    }

    private void Reload()
    {
        var currentPath = _allItems.FirstOrDefault(item => item.IsCurrent)?.Path;

        _allItems.Clear();
        foreach (var info in _store.Repositories)
        {
            var item = new RepositoryItemViewModel(info, Open, Remove, row => ShowInFilesRequested?.Invoke(row.Path));
            item.IsCurrent = string.Equals(info.Path, currentPath, StringComparison.OrdinalIgnoreCase);
            item.ShortcutText = _allItems.Count < 9 ? Hotkeys.Show($"Ctrl+{_allItems.Count + 1}") : string.Empty;
            _allItems.Add(item);
        }

        OnPropertyChanged(nameof(HasRepositories));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        Items.Clear();

        foreach (var item in _allItems)
        {
            if (FilterText.Length == 0 || item.Name.Contains(FilterText, StringComparison.OrdinalIgnoreCase))
            {
                Items.Add(item);
            }
        }
    }
}
