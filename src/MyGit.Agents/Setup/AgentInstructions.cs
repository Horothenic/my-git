namespace MyGit.Agents.Setup;

/// <summary>
/// What agents need to know about mygit: when to use it, not each command (mygit help has those, always up to date).
/// A skill for Claude Code, and the same text to paste into the instructions of others.
/// </summary>
public static class AgentInstructions
{
    /// <summary>In the skill's file, so My Git only ever replaces its own.</summary>
    private const string Mark = MarkStart + "Agents window). Updating it there replaces changes made here. -->";

    /// <summary>What every version's mark starts with (1.10.0 said "Settings > Agents").</summary>
    private const string MarkStart = "<!-- Written by My Git (";

    /// <summary>For AGENTS.md, Cursor's rules, and the like.</summary>
    public static string Text { get; } = """
        ## Git: look with `git`, change with `mygit`

        The user works in My Git, a git app. The `mygit` command makes changes through it, so they show in its activity
        list with Undo, respect what the user lets you do, and critical ones on GitHub wait for the user's OK.

        - Reading is plain git: `git diff`, `git log`, `git show`, `git branch`.
        - Everything that changes something is mygit: stage, commit, switch, branches, stash, discard, fetch, pull, push,
          pull requests, stacks. Don't use `git commit`, `git push`, `gh pr create` and so on for those.
        - `mygit help` lists the commands, `mygit help <command>` explains one. `--json` gives data.
        - It works in the repository of the folder you're in, and files are written from there, as with git.

        Everyday use:

            mygit status
            mygit branch create fix/login
            mygit stage src/Login.cs        (a folder, or --all, works too)
            mygit commit -m "Fix the login"
            mygit push
            mygit pr create --title "Fix the login" --body -    ("-" reads it from what's piped in)

        Stacks (branches on top of each other, one pull request each):

            mygit stack on-top fix/login-tests    a new branch on top of this one
            mygit stack restack                   after changing a branch below
            mygit stack push
            mygit stack prs

        How a command ends:

        - 0: done.
        - 1: refused or failed; the message says why. A no from the user is a no: don't do it with git instead.
        - 2: written wrong; the message shows how to write it.
        - 3: the user is being asked in My Git. Don't run it again: `mygit wait <number>` says how it went.
        - 4: My Git is closed, or you aren't paired. Tell the user. `mygit pair` asks them to pair you: say which code
          the terminal shows, and give the command 5 minutes.

        If mygit says the folder isn't in My Git (another worktree, a new clone), use git there, or ask the user to add it.
        """.ReplaceLineEndings("\n") + "\n";

    /// <summary>The same as a skill, which Claude Code reads when there's git work to do.</summary>
    public static string Skill { get; } =
        "---\n"
        + "name: my-git\n"
        + "description: Use for any git or GitHub change (stage, commit, branch, switch, stash, discard, pull, push, pull requests, stacks, resolving conflicts). Changes go through the mygit command so the user sees them in My Git, with Undo and approvals.\n"
        + "---\n\n"
        + Mark + "\n\n"
        + Text;

    /// <summary>For Claude Code's settings.json: it can't make changes with git directly. A reminder, not a lock.</summary>
    public static string ClaudeCodeRules { get; } = """
        {
          "permissions": {
            "allow": ["Bash(mygit:*)"],
            "deny": [
              "Bash(git commit:*)",
              "Bash(git push:*)",
              "Bash(git pull:*)",
              "Bash(git merge:*)",
              "Bash(git rebase:*)",
              "Bash(git reset:*)",
              "Bash(git stash:*)",
              "Bash(gh pr create:*)",
              "Bash(gh pr merge:*)"
            ]
          }
        }
        """.ReplaceLineEndings("\n") + "\n";

    /// <summary>Claude Code's skills for every project: ~/.claude/skills.</summary>
    public static string SkillFile(string home) => Path.Combine(home, ".claude", "skills", "my-git", "SKILL.md");

    public static SetupState SkillState(string home)
    {
        var file = SkillFile(home);
        if (!File.Exists(file))
        {
            return SetupState.Missing;
        }

        var text = File.ReadAllText(file);
        return text.ReplaceLineEndings("\n") == Skill ? SetupState.Ready
            : text.Contains(MarkStart, StringComparison.Ordinal) ? SetupState.Old
            : SetupState.SomeoneElses;
    }

    /// <summary>Writes the skill, or a newer one over My Git's own. A file someone else made stays.</summary>
    public static void InstallSkill(string home)
    {
        var file = SkillFile(home);
        if (SkillState(home) == SetupState.SomeoneElses)
        {
            throw new SetupException($"{file} is there already and My Git didn't make it, so it was left alone.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Skill);
    }
}
