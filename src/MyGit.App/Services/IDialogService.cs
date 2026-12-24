namespace MyGit.App.Services;

/// <summary>
/// Opens the app's dialogs. View models call this instead of creating windows themselves.
/// </summary>
public interface IDialogService
{
    /// <summary>Shows the GitHub sign-in dialog. Returns true if the user signed in.</summary>
    Task<bool> ShowSignInAsync();

    /// <summary>Shows the clone dialog. Returns the cloned folder, or null if cancelled.</summary>
    Task<string?> ShowCloneAsync();

    /// <summary>Asks a yes/no question with a red confirm button. Returns true if confirmed.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>Like <see cref="ConfirmAsync"/>, with a tickbox. Returns whether confirmed, and the tickbox state.</summary>
    Task<(bool Confirmed, bool Option)> ConfirmWithOptionAsync(string title, string message, string confirmText, string optionText, bool optionDefault, bool dangerous);

    /// <summary>Asks with several buttons. Returns the clicked index, or -1 if the dialog was closed.</summary>
    Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, int dangerIndex = -1);

    /// <summary>Asks for a name (branch, tag). Returns null when cancelled.</summary>
    Task<NameDialogResult?> AskNameAsync(NameDialogOptions options);

    /// <summary>Shows "Find a commit" or a file's history; the view model says which commit to go to, if any.</summary>
    Task ShowCommitFinderAsync(ViewModels.History.CommitFinderViewModel viewModel);

    /// <summary>Shows who changed each line of a file; the view model says which commit to go to, if any.</summary>
    Task ShowBlameAsync(ViewModels.History.BlameViewModel viewModel);

    /// <summary>Shows a branch picker; returns the chosen branch, or null when cancelled.</summary>
    Task<string?> PickBranchAsync(ViewModels.PickBranchViewModel viewModel);

    /// <summary>Shows the Create pull request dialog. Returns true when GitHub created it.</summary>
    Task<bool> ShowCreatePullRequestAsync(ViewModels.PullRequests.CreatePullRequestViewModel viewModel);

    /// <summary>Shows "New stack from existing branches". Returns true when the user pressed Create stack.</summary>
    Task<bool> ShowNewStackAsync(ViewModels.Stacks.NewStackViewModel viewModel);

    /// <summary>Shows "Delete 3 merged branches?". Returns true when the user pressed Delete.</summary>
    Task<bool> ShowCleanUpMergedAsync(ViewModels.CleanUpMergedViewModel viewModel);

    /// <summary>Shows the Settings window (changes apply as they're made).</summary>
    Task ShowSettingsAsync();

    /// <summary>Shows the Agents window (changes apply as they're made).</summary>
    Task ShowAgentsAsync();

    /// <summary>Shows the list of keyboard shortcuts.</summary>
    Task ShowShortcutsAsync();

    /// <summary>Agents > Advanced > Pair by hand: a name and level, then the new token and how to use it.</summary>
    Task ShowPairAgentAsync(ViewModels.PairAgentViewModel viewModel);

    /// <summary>Asks how far to reset (soft / mixed / hard). Returns null when cancelled.</summary>
    Task<MyGit.Core.History.ResetMode?> AskResetAsync(string branch, string shortSha, int commitsUndone);
}
