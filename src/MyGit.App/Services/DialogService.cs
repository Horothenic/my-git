using Avalonia.Controls;
using MyGit.App.ViewModels;
using MyGit.App.Views;

namespace MyGit.App.Services;

/// <summary>
/// <see cref="IDialogService"/> that shows every dialog as a card inside the main window (see <see cref="DialogHost"/>):
/// the window dims and the card sits on top, like the branch picker.
/// </summary>
public sealed class DialogService : IDialogService
{
    private readonly Window _owner;
    private readonly DialogHost _host;
    private readonly Func<SignInViewModel> _createSignIn;
    private readonly Func<IFolderPicker, CloneViewModel> _createClone;
    private readonly Func<IFolderPicker, SettingsViewModel> _createSettings;
    private readonly Func<AgentsViewModel> _createAgents;

    /// <param name="createClone">Builds the clone view model; gets a folder picker owned by the main window.</param>
    /// <param name="createSettings">Builds the Settings view model; gets a folder picker owned by the main window.</param>
    public DialogService(
        Window owner,
        Func<SignInViewModel> createSignIn,
        Func<IFolderPicker, CloneViewModel> createClone,
        Func<IFolderPicker, SettingsViewModel> createSettings,
        Func<AgentsViewModel> createAgents)
    {
        _owner = owner;
        _host = ((MainWindow)owner).Dialogs;
        _createSignIn = createSignIn;
        _createClone = createClone;
        _createSettings = createSettings;
        _createAgents = createAgents;
    }

    public async Task ShowSettingsAsync()
    {
        var window = new SettingsWindow();
        var viewModel = _createSettings(new FolderPicker(_owner));
        window.DataContext = viewModel;
        await _host.ShowAsync(window);
    }

    public async Task ShowAgentsAsync()
    {
        var viewModel = _createAgents();
        await _host.ShowAsync(new AgentsWindow { DataContext = viewModel });
        viewModel.Detach();
    }

    public Task ShowShortcutsAsync() => _host.ShowAsync(new ShortcutsWindow());

    public Task ShowPairAgentAsync(PairAgentViewModel viewModel) => _host.ShowAsync(new PairAgentWindow { DataContext = viewModel });

    public Task<bool> ShowSignInAsync() => ShowSignInOnTopAsync();

    public async Task<string?> ShowCloneAsync()
    {
        var window = new CloneWindow();
        var viewModel = _createClone(new FolderPicker(_owner));
        window.DataContext = viewModel;
        string? clonedPath = null;

        viewModel.Finished += path =>
        {
            clonedPath = path;
            window.Close();
        };

        viewModel.SignInRequested += async () =>
        {
            if (await ShowSignInOnTopAsync())
            {
                await viewModel.OnSignedInAsync();
            }
        };

        window.Opened += () => _ = viewModel.LoadAsync();

        // Esc while a clone runs cancels it too.
        // (StopCloning, not CancelCommand: that would ask the closing card to close again.)
        window.Cancelling = viewModel.StopCloning;

        await _host.ShowAsync(window);
        return clonedPath;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var window = new ConfirmWindow(title, message, confirmText);
        await _host.ShowAsync(window);
        return window.Confirmed;
    }

    public async Task<(bool Confirmed, bool Option)> ConfirmWithOptionAsync(string title, string message, string confirmText, string optionText, bool optionDefault, bool dangerous)
    {
        var window = new ConfirmWindow(title, message, confirmText, optionText, optionDefault, dangerous);
        await _host.ShowAsync(window);
        return (window.Confirmed, window.IsOptionChecked);
    }

    public async Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, int dangerIndex = -1)
    {
        var window = new ChoiceWindow(title, message, choices, dangerIndex);
        await _host.ShowAsync(window);
        return window.Choice;
    }

    public async Task<NameDialogResult?> AskNameAsync(NameDialogOptions options)
    {
        var window = new NameWindow(options);
        await _host.ShowAsync(window);
        return window.Result;
    }

    public async Task<MyGit.Core.History.ResetMode?> AskResetAsync(string branch, string shortSha, int commitsUndone)
    {
        var window = new ResetWindow(branch, shortSha, commitsUndone);
        await _host.ShowAsync(window);
        return window.Result;
    }

    public Task ShowCommitFinderAsync(ViewModels.History.CommitFinderViewModel viewModel) =>
        _host.ShowAsync(new CommitFinderWindow { DataContext = viewModel });

    public Task ShowBlameAsync(ViewModels.History.BlameViewModel viewModel) =>
        _host.ShowAsync(new BlameWindow { DataContext = viewModel });

    public async Task<string?> PickBranchAsync(ViewModels.PickBranchViewModel viewModel)
    {
        var window = new PickBranchWindow { DataContext = viewModel };
        await _host.ShowAsync(window);
        return viewModel.Chosen;
    }

    public async Task<bool> ShowCreatePullRequestAsync(ViewModels.PullRequests.CreatePullRequestViewModel viewModel)
    {
        var window = new CreatePullRequestWindow { DataContext = viewModel };
        await _host.ShowAsync(window);
        return viewModel.Created is not null;
    }

    public async Task<bool> ShowNewStackAsync(ViewModels.Stacks.NewStackViewModel viewModel)
    {
        var window = new NewStackWindow { DataContext = viewModel };
        await _host.ShowAsync(window);
        return viewModel.Result is not null;
    }

    public async Task<bool> ShowCleanUpMergedAsync(ViewModels.CleanUpMergedViewModel viewModel)
    {
        var window = new CleanUpMergedWindow { DataContext = viewModel };
        await _host.ShowAsync(window);
        return viewModel.Result is not null;
    }

    private async Task<bool> ShowSignInOnTopAsync()
    {
        var viewModel = _createSignIn();
        var window = new SignInWindow { DataContext = viewModel };
        var signedIn = false;

        viewModel.Finished += success =>
        {
            signedIn = success;
            window.Close();
        };

        window.Opened += () => _ = viewModel.StartAsync();

        // Esc stops waiting for GitHub.
        // (StopWaiting, not CancelCommand: that would ask the closing card to close again.)
        window.Cancelling = viewModel.StopWaiting;

        await _host.ShowAsync(window);
        return signedIn;
    }
}
