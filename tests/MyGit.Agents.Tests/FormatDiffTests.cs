using MyGit.Agents.Tools;
using MyGit.Core.Diffs;

namespace MyGit.Agents.Tests;

public sealed class FormatDiffTests
{
    [Fact]
    public void A_diff_is_written_unified_with_its_hunk_headers()
    {
        var diff = new FileDiff("src/a.txt", [new DiffHunk("@@ -1,2 +1,2 @@", 1, 1,
        [
            new DiffLine(DiffLineKind.Context, "one", 1, 1),
            new DiffLine(DiffLineKind.Removed, "two", 2, null),
            new DiffLine(DiffLineKind.Added, "TWO", null, 2, NoNewlineAtEnd: true),
        ])], IsBinary: false);

        var text = ReadTools.FormatDiff(diff).ReplaceLineEndings("\n");

        Assert.Equal("--- src/a.txt\n+++ src/a.txt\n@@ -1,2 +1,2 @@\n one\n-two\n+TWO\n\\ No newline at end of file\n", text);
    }

    [Fact]
    public void A_very_long_diff_is_cut_at_a_whole_line_and_says_so()
    {
        Assert.Equal("+one\n+two\n", ToolText.CutDiff("+one\n+two\n", max: 10));

        var cut = ToolText.CutDiff("+one\n+two\n+three\n", max: 12);

        Assert.StartsWith("+one\n+two\n[Cut here", cut);
        Assert.DoesNotContain("three", cut);
    }

    [Fact]
    public void Binary_and_empty_diffs_say_so()
    {
        Assert.Equal("img.png: binary file, no text diff.", ReadTools.FormatDiff(FileDiff.Binary("img.png")));
        Assert.Equal("a.txt: no changes.", ReadTools.FormatDiff(new FileDiff("a.txt", [], IsBinary: false)));
    }
}
