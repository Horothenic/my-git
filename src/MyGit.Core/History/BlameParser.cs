using System.Globalization;

namespace MyGit.Core.History;

/// <summary>A line of a file, and the commit that last changed it.</summary>
/// <param name="Number">Line number, from 1.</param>
/// <param name="Sha">Full commit id; null for a line you changed and didn't commit yet.</param>
/// <param name="Subject">The commit's message, first line.</param>
public sealed record BlameLine(int Number, string Text, string? Sha, string Author, DateTimeOffset AuthoredAt, string Subject);

/// <summary>Reads <c>git blame --porcelain</c>: a commit's author and date come only with its first line.</summary>
public static class BlameParser
{
    private sealed class Commit
    {
        public string Author { get; set; } = string.Empty;

        public DateTimeOffset AuthoredAt { get; set; }

        public string Subject { get; set; } = string.Empty;
    }

    public static IReadOnlyList<BlameLine> Parse(string output)
    {
        var lines = new List<BlameLine>();
        var commits = new Dictionary<string, Commit>(StringComparer.Ordinal);
        string? sha = null;
        var commit = new Commit();
        var number = 0;

        foreach (var row in output.Split('\n'))
        {
            if (row.StartsWith('\t'))
            {
                if (sha is not null)
                {
                    var committed = sha.Any(character => character != '0');
                    lines.Add(new BlameLine(number, row[1..].TrimEnd('\r'), committed ? sha : null, commit.Author, commit.AuthoredAt, commit.Subject));
                }

                sha = null; // the next row starts a new line of the file
                continue;
            }

            if (sha is null)
            {
                // "<commit> <line then> <line now> [<how many>]"
                if (row.Split(' ') is [var id, _, var now, ..] && int.TryParse(now, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                {
                    sha = id;
                    if (!commits.TryGetValue(id, out var known))
                    {
                        known = new Commit();
                        commits.Add(id, known);
                    }

                    commit = known;
                }

                continue;
            }

            var space = row.IndexOf(' ');
            var value = space < 0 ? string.Empty : row[(space + 1)..].TrimEnd('\r');
            switch (space < 0 ? row : row[..space])
            {
                case "author":
                    commit.Author = value;
                    break;
                case "author-time" when long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds):
                    commit.AuthoredAt = DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime();
                    break;
                case "summary":
                    commit.Subject = value;
                    break;
            }
        }

        return lines;
    }
}
