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

        return labels;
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

    private static string Describe(DateTimeOffset when)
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
