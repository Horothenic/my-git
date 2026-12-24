namespace MyGit.Core.Settings;

/// <summary>
/// App-wide preferences that are not tied to one repository.
/// </summary>
public sealed class AppSettings
{
    /// <summary>The repository that was open when the app last closed.</summary>
    public string? LastRepositoryPath { get; set; }

    /// <summary>The folder the last clone went into (the parent, not the repo folder).</summary>
    public string? LastCloneFolder { get; set; }

    /// <summary>Show Unstaged and Staged as flat lists of paths instead of folder trees.</summary>
    public bool FlatFileList { get; set; }

    /// <summary>"Dark" or "Light".</summary>
    public string Theme { get; set; } = "Dark";

    /// <summary>The code editor for "Open in editor" (an id like "vscode"); null picks the first one installed.</summary>
    public string? Editor { get; set; }

    /// <summary>The terminal for "Open in terminal" (an id like "windowsterminal"); null picks the first one installed.</summary>
    public string? Terminal { get; set; }

    /// <summary>The merge tool listed first for conflicts (its name, e.g. "VS Code"); null lists them as found.</summary>
    public string? MergeTool { get; set; }

    /// <summary>Whether "stash my changes and bring them back" starts ticked before a rebase.</summary>
    public bool AutoStashByDefault { get; set; } = true;

    /// <summary>Fetch from GitHub every few minutes while My Git is open. Off until turned on: it uses the network by itself.</summary>
    public bool FetchInBackground { get; set; }

    /// <summary>The width of the Changes tab's file lists (Unstaged / Staged), as last dragged; null is the default.</summary>
    public double? ChangesFileListWidth { get; set; }

    /// <summary>The main window was maximized when it closed (it opens maximized the first time).</summary>
    public bool WindowMaximized { get; set; } = true;

    /// <summary>Where the main window was when not maximized, in screen pixels (null: centered).</summary>
    public int? WindowX { get; set; }

    public int? WindowY { get; set; }

    /// <summary>The main window's size when not maximized (null: the default 1280 × 800).</summary>
    public double? WindowWidth { get; set; }

    public double? WindowHeight { get; set; }

    /// <summary>Where the splitters were dragged, by name (e.g. "History.Branches": the branch column's width).</summary>
    public Dictionary<string, double> SplitterSizes { get; set; } = [];

    /// <summary>Agents (Claude Code, Cursor) can connect to My Git while it's open: Settings > Agents. Off until turned on.</summary>
    public bool AgentsEnabled { get; set; }

    /// <summary>The port agents connect to on this computer (http://127.0.0.1:port/mcp).</summary>
    public int AgentsPort { get; set; } = 47100;

    /// <summary>Whether "Assign to me" starts ticked when creating a pull request (the last choice).</summary>
    public bool AssignPullRequestsToMe { get; set; } = true;

    /// <summary>
    /// Reviewers picked before, newest first, per GitHub repository ("owner/name"): "login" or "team:slug".
    /// They come first in the Reviewers search.
    /// </summary>
    public Dictionary<string, List<string>> RecentReviewers { get; set; } = [];
}
