# My Git

A Git desktop client for Windows and macOS (Apple Silicon), built with .NET 10 and Avalonia.

Focus areas: rebase and interactive rebase, a safe sync workflow, **stacked pull requests** that stay in sync when you push, and AI agents that can work in your repositories through My Git.

> Work in progress, built phase by phase. See the pull requests for progress.

## Requirements

- Windows 10 or 11, or a Mac with Apple Silicon
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Git 2.38 or newer, on `PATH` ([Git for Windows](https://git-scm.com/download/win), or [Git for macOS](https://git-scm.com/download/mac))

## Run

```
dotnet run --project src/MyGit.App
```

Every local build also copies the runnable app to `app\` at the repo root (ignored by git), so you can always launch `app\MyGit.exe` (`app/MyGit` on a Mac). If My Git is running during a build, its files are locked: the build still succeeds but warns that `app\` wasn't updated.

## Test

```
dotnet test MyGit.slnx
```

## Layout

| Project | What lives there |
|---|---|
| `src/MyGit.App` | Avalonia UI: `Views` (XAML), `ViewModels`, `Styles`, `Services` |
| `src/MyGit.Core` | Git and repository logic, no UI code. All git writes go through `GitRunner`. |
| `src/MyGit.GitHub` | GitHub sign-in (device flow), the account and token, repository listing (Octokit) |
| `src/MyGit.Cli` | The `mygit` command: sends what's typed to the running app and prints the answer |
| `src/MyGit.Agents` | What `mygit` talks to: the commands, pairing, approvals and activity log |
| `tests/MyGit.Core.Tests` | xUnit tests that run against real temporary git repositories |
| `tests/MyGit.Agents.Tests` | xUnit tests for the `mygit` command, end to end |
| `tests/MyGit.App.Tests` | xUnit tests for view models and platform texts (no window is opened) |

App data lives in `%APPDATA%\MyGit`, or `~/Library/Application Support/My Git` on a Mac (`repositories.json`, `settings.json`, `agents.json`, `agent-tokens.json`, `agent-activity.json`). My Git adds no files to your working tree; a stack's order is kept in the repository's own `.git/config` (`branch.<name>.mygit-parent` and `mygit-base`).

## GitHub account

My Git signs in with one GitHub account through GitHub's device flow (the "My Git" OAuth App).

- The token is stored in Windows Credential Manager, or the Keychain on a Mac, as `MyGit:github.com`, never in a file.
- Git commands that My Git runs get the token through `GIT_CONFIG_*` environment variables, so it never appears in a command line or in your git config. Git you run in a terminal keeps using its own credentials.
- Signing out deletes the token.

## Agents

Claude Code, Cursor and other agents that can run commands work through My Git with `mygit`. Their changes show in the app, with Undo, and the critical ones wait for your OK. The rule is: **look with `git`, change with `mygit`**.

Set it up once in the **Agents** window (click your name, then **Agents…**). It only works while My Git is open.

1. Turn on agent access.
2. Install the `mygit` command (a link in `~/.local/bin` on a Mac, your PATH on Windows).
3. Install the instructions for Claude Code (a skill in `~/.claude/skills/my-git`). For another agent, copy them from **Advanced** into its rules.
4. Ask the agent to run `mygit pair`. My Git shows a card with the same code as the terminal, where you choose what it can do. Each agent needs this once, so no other program on your computer can use My Git without asking.

`mygit help` lists the commands and `mygit help <command>` explains one. It works in your own terminal too.

| Access | What the agent can do |
|---|---|
| Read only | Status, stacks, and pull requests with their checks and comments (the rest is plain `git`) |
| Read and local changes | Also stage (whole files or single hunks), commit, branch, switch, stash, discard, fetch, pull, go on after conflicts, and make or restack stacks |
| Everything | Also push, open and merge pull requests, sync stacks, and delete GitHub branches |

- The app listens on `http://127.0.0.1:47100`, on this computer only (the port can be changed in **Advanced**), and every command needs a paired agent's token. `mygit` keeps its tokens in `agent-tokens.json` in the app data folder; My Git keeps only their hashes.
- When a command needs your OK it waits a little, then ends with a number: `mygit wait <number>` says how it went. Exit codes: 0 done, 1 refused or failed, 2 written wrong, 3 still waiting, 4 My Git can't be reached.
- `mygit` guides agents, it doesn't lock them in: one that can run `git` can still change things with it. **Copy rules** in **Advanced** gives you rules for Claude Code that stop the usual ones.
- For an agent on another computer, use **Pair by hand** in **Advanced**, which shows the token and the SSH tunnel to set up.
- Coming from the MCP server: remove it from your agent (`claude mcp remove my-git`) and follow the steps above. Tokens you already paired keep working.
- Force pushes, pushes to the default branch, stack pushes, stack syncs, merges, deleting a GitHub branch and aborting a stopped rebase or merge wait for your OK on a card in My Git. No answer in 10 minutes means no.
- The robot button lists the last 200 changes agents made. The ones since My Git started have Undo, where a change can be taken back.
