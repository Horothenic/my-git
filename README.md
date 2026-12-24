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
| `src/MyGit.Agents` | The MCP server agents connect to: its tools, pairing, approvals and activity log |
| `tests/MyGit.Core.Tests` | xUnit tests that run against real temporary git repositories |
| `tests/MyGit.Agents.Tests` | xUnit tests for the MCP server and its tools |
| `tests/MyGit.App.Tests` | xUnit tests for view models and platform texts (no window is opened) |

App data lives in `%APPDATA%\MyGit`, or `~/Library/Application Support/My Git` on a Mac (`repositories.json`, `settings.json`, `agents.json`, `agent-activity.json`). My Git adds no files to your working tree; a stack's order is kept in the repository's own `.git/config` (`branch.<name>.mygit-parent` and `mygit-base`).

## GitHub account

My Git signs in with one GitHub account through GitHub's device flow (the "My Git" OAuth App).

- The token is stored in Windows Credential Manager, or the Keychain on a Mac, as `MyGit:github.com`, never in a file.
- Git commands that My Git runs get the token through `GIT_CONFIG_*` environment variables, so it never appears in a command line or in your git config. Git you run in a terminal keeps using its own credentials.
- Signing out deletes the token.

## Agents (MCP)

Claude Code, Cursor and other MCP agents can use the repositories added to My Git. It's off until you turn it on in **Settings > Agents**, and only works while My Git is open.

1. Turn on **Agent access**.
2. Press **Pair an agent**, name it and choose what it can do.
3. Paste the command (Claude Code) or config (Cursor) it shows. The token is shown once; My Git keeps only its hash.

| Access | What the agent can do |
|---|---|
| Read only | Status, diffs, history, branches and what they change, stacks, stashes, and pull requests with their checks and comments |
| Read and local changes | Also stage (whole files or single hunks), commit, branch, switch, stash, discard, fetch, pull, go on after conflicts, and make or restack stacks |
| Everything | Also push, open and merge pull requests, sync stacks, and delete GitHub branches |

- The server listens on `http://127.0.0.1:47100/mcp`, on this computer only (the port can be changed in Settings), and every request needs a paired agent's token.
- Force pushes, pushes to the default branch, stack pushes, stack syncs, merges, deleting a GitHub branch and aborting a stopped rebase or merge wait for your OK on a card in My Git. No answer in 10 minutes means no.
- The robot button lists the last 200 changes agents made. The ones since My Git started have Undo, where a change can be taken back.
