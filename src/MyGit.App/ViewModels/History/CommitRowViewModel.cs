using System.Globalization;
using MyGit.App.Controls;
using MyGit.Core.History;

namespace MyGit.App.ViewModels.History;

/// <summary>A branch, tag or HEAD label on a commit row.</summary>
public sealed class RefLabelViewModel(RefLabel label, bool isCurrent = false)
{
    public string Name { get; } = label.Name;

    public RefKind Kind { get; } = label.Kind;

    public bool IsHead => Kind == RefKind.Head;

    /// <summary>The branch you're on: one solid label with a check, instead of "HEAD" plus the branch.</summary>
    public bool IsCurrent { get; } = isCurrent;

    public bool IsLocal => Kind == RefKind.LocalBranch && !IsCurrent;

    public bool IsRemote => Kind == RefKind.RemoteBranch;

    public bool IsTag => Kind == RefKind.Tag;

    /// <summary>
    /// "origin" when this local branch and origin/its-name are on this same commit: one label with "origin" joined on
    /// its end, instead of two.
    /// </summary>
    public string? JoinedRemote { get; init; }

    public bool HasJoinedRemote => JoinedRemote is not null;

    public string? ToolTip => JoinedRemote is { } remote ? $"{Name} and {remote}/{Name} are on this commit" : null;
}

/// <summary>One row of the History list: graph, labels, message, author, date.</summary>
public sealed class CommitRowViewModel
{
    public CommitRowViewModel(CommitSummary commit, GraphRow graph, GraphPalette palette)
    {
        Commit = commit;
        Graph = graph;
        Palette = palette;
        Refs = Labels(commit.Refs);
        DateText = Describe(commit.AuthoredAt);
        DateToolTip = commit.AuthoredAt.ToString("f", CultureInfo.CurrentCulture);
    }

    // git's "HEAD -> main" comes as HEAD then main: shown as one "current branch" label. A detached HEAD stays HEAD.
    private static List<RefLabelViewModel> Labels(IReadOnlyList<RefLabel> refs)
    {
        var labels = new List<RefLabelViewModel>();
        for (var index = 0; index < refs.Count; index++)
        {
            if (refs[index].Kind == RefKind.Head && index + 1 < refs.Count && refs[index + 1].Kind == RefKind.LocalBranch)
            {
                labels.Add(new RefLabelViewModel(refs[++index], isCurrent: true));
                continue;
            }

            labels.Add(new RefLabelViewModel(refs[index]));
        }

        return JoinRemotes(labels);
    }

    // A local branch with its remote copy on the same commit ("main" and "origin/main"): one label, "main | origin".
    // origin wins when several remotes have it.
    private static List<RefLabelViewModel> JoinRemotes(List<RefLabelViewModel> labels)
    {
        var joined = new List<RefLabelViewModel>(labels.Count);
        var used = new HashSet<RefLabelViewModel>();
        foreach (var label in labels)
        {
            if (label.Kind != RefKind.LocalBranch)
            {
                continue;
            }

            var remote = labels
                .Where(other => other.IsRemote && !used.Contains(other) && other.Name.IndexOf('/') is var slash && slash > 0 && other.Name[(slash + 1)..] == label.Name)
                .OrderByDescending(other => other.Name.StartsWith("origin/", StringComparison.Ordinal))
                .FirstOrDefault();
            if (remote is not null)
            {
                used.Add(remote);
                used.Add(label);
                joined.Add(new RefLabelViewModel(new RefLabel(label.Kind, label.Name), label.IsCurrent) { JoinedRemote = remote.Name[..remote.Name.IndexOf('/')] });
            }
        }

        // Keep the order git gave, with each joined pair where its local branch was.
        var result = new List<RefLabelViewModel>(labels.Count);
        foreach (var label in labels)
        {
            if (!used.Contains(label))
            {
                result.Add(label);
            }
            else if (label.Kind == RefKind.LocalBranch && joined.FirstOrDefault(item => item.Name == label.Name) is { } pair)
            {
                result.Add(pair);
            }
        }

        return result;
    }

    public CommitSummary Commit { get; }

    public GraphRow Graph { get; }

    /// <summary>How the graph is colored (shared by every row of one load).</summary>
    public GraphPalette Palette { get; }

    /// <summary>Not your commit (it's on a pinned branch too, or only there): drawn faded.</summary>
    public bool IsDimmed => !Palette.IsYours(Sha);

    /// <summary>The tip of the branch you're on: its row is highlighted.</summary>
    public bool IsCurrentTip => Refs.Any(label => label.IsCurrent);

    public string Sha => Commit.Sha;

    public string ShortSha => Commit.ShortSha;

    public string Subject => Commit.Subject;

    public string Author => Commit.Author;

    public IReadOnlyList<RefLabelViewModel> Refs { get; }

    public bool HasRefs => Refs.Count > 0;

    /// <summary>The first tag on this commit, for "Create branch from tag…".</summary>
    public string? FirstTag => Commit.Refs.FirstOrDefault(label => label.Kind == RefKind.Tag)?.Name;

    public bool HasTag => FirstTag is not null;

    public string DateText { get; }

    public string DateToolTip { get; }

    /// <summary>"5 min ago", "yesterday", then the date.</summary>
    internal static string Describe(DateTimeOffset when)
    {
        var age = DateTimeOffset.Now - when;
        return age switch
        {
            { TotalMinutes: < 1 } => "just now",
            { TotalMinutes: < 60 } => $"{(int)age.TotalMinutes} min ago",
            { TotalHours: < 24 } => $"{(int)age.TotalHours} h ago",
            { TotalDays: < 2 } => "yesterday",
            { TotalDays: < 7 } => $"{(int)age.TotalDays} days ago",
            _ => when.ToString("MMM d, yyyy", CultureInfo.CurrentCulture),
        };
    }
}
