# rtfx

[![CI](https://github.com/a7ex-turcan/rtfx/actions/workflows/ci.yml/badge.svg)](https://github.com/a7ex-turcan/rtfx/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/a7ex-turcan/rtfx)](https://github.com/a7ex-turcan/rtfx/releases/latest)

Lets **Claude Code** and **Google Antigravity CLI (`agy`)** hand coding jobs to **GitHub Copilot
CLI**, **Claude Code**, or **Antigravity CLI (`agy`)** — on another machine or locally — the way
they hand work to a subagent. The calling agent writes the brief and reviews the result; the worker
agent does the typing, on its own quota/credits, in its own git worktree. Work comes back as a git
branch that nobody pushed.

```text
 your machine                                  worker machine (or local runner)
 ------------                                  --------------------------------
 Claude Code or agy                            the runner (a scheduled task)
   |  eleven tools                               |  one Copilot / Claude / agy process per job,
 rtfx.exe mcp  -- scp/ssh (or local folder) -->  |  each in its own git worktree
   |                                             |
 your checkout  <------ a git bundle ----------  the job's branch
```

- **The runner** (PowerShell 7) lives on a *worker* machine (or locally on your own machine for
  same-machine delegation such as Claude ↔ agy). It watches a folder for jobs and starts one
  `copilot`, `claude`, or `agy` process per job.
- **The MCP server** (.NET 10, `rtfx.exe mcp`) runs next to Claude Code or `agy` and gives it
  eleven tools: delegate, fan_out, wait, status, logs, result, diff, fetch, abort, discard, models.
  It routes each agent to either a remote runner over `scp`/`ssh` or a local runner folder
  (`remoteHost: "."`), and to nothing else.

A job is either a *write* job, which commits on a new branch, or a *read* job, which changes
nothing and may build and run tests. No job can push. A write job's branch reaches your checkout
only when you fetch it, and fetching adds the branch without touching your working tree.

## Quick start

You need a Windows machine running the runner (a second machine over ssh, or your own machine for
same-machine delegation like Claude ↔ agy):

| the worker | your machine |
| --- | --- |
| PowerShell 7, git | Claude Code and/or Antigravity CLI (`agy`), git, ssh |
| `copilot`, `claude`, and/or `agy` CLI, signed in in your desktop session | the .NET 10 runtime |
| an OpenSSH server you can log in to with a key (skip for local runner) | an ssh name for the worker that logs in without a prompt (or `"."` for local) |
| a checkout of each repository, in one folder | a checkout of the same repositories, in one folder |

The short version follows. [Getting started](docs/getting-started.md) has every step in full, with
a check after each one and what to do when the check fails.

**1. On the worker**, in your desktop session, install and start the runner:

```powershell
gh release download --repo a7ex-turcan/rtfx --pattern 'rtfx-runner-*'
Expand-Archive (Get-Item rtfx-runner-*.zip) -DestinationPath C:\rtfx -Force
pwsh -NoProfile -File C:\rtfx\install-task.ps1
```

It ends by printing the runner's first heartbeat.

**2. On your machine**, install the MCP server and register it with Claude Code and/or `agy`:

```powershell
gh release download --repo a7ex-turcan/rtfx --pattern 'rtfx-server-*'
Expand-Archive (Get-Item rtfx-server-*.zip) -DestinationPath C:\Tools\rtfx -Force

# Claude Code
claude mcp add --scope user rtfx -- C:\Tools\rtfx\rtfx.exe mcp

# Antigravity CLI (agy)
agy mcp add rtfx -- C:\Tools\rtfx\rtfx.exe mcp
```

**3. Tell both halves where things are.** Skip this if the worker's ssh name is `rtfx-worker`, the
runner is in `C:\rtfx`, and both machines keep their checkouts in `%USERPROFILE%\source\repos`:
those are the defaults. Otherwise, on your machine, in `C:\Tools\rtfx\config.json` — you can also
route each agent to a different runner (remote or local `"."`):

```json
{
  "remoteHost": "rtfx-worker",
  "remoteRoot": "C:/rtfx",
  "localRepos": "D:\\Repos",
  "agents": {
    "copilot": { "remoteHost": "rtfx-worker", "remoteRoot": "C:/rtfx", "defaultModel": "gpt-6-luna" },
    "claude":  { "remoteHost": ".", "remoteRoot": "C:/rtfx-local", "defaultModel": "sonnet" },
    "agy":     { "remoteHost": ".", "remoteRoot": "C:/rtfx-local", "defaultModel": "gemini-4-neon-high" }
  }
}
```

and on the worker, in `C:\rtfx\config.json`, followed by `install-task.ps1` again:

```json
{ "reposRoot": "D:\\Repos" }
```

**4. In Claude Code or `agy`**, ask for a job in words:

```text
Use rtfx to check the runner's status.

Use rtfx to run a read job in my-repo with agy: what does the README cover, and does the project build?

Use rtfx to add unit tests for the date parser in my-repo using copilot. Ticket ABC-123.

Use rtfx to review the auth changes in my-repo using claude.
```

Behind a write job:

```text
delegate(repo: "my-repo", agent: "copilot", ticket: "ABC-123", task: "Add unit tests for DateParser.Parse ...")
wait(job_ids: [...])        done, 2.3 credits
result(job_id: ...)         the agent's report, the commits, the changed files, any warnings
diff(job_id: ...)           the change as a patch, read before anything touches your checkout
fetch(job_id: ...)          the branch rtfx/<job id> now exists in your checkout of my-repo
```

The job cannot ask anything back, so the brief has to carry what to do, where, what done means and
how to verify it.

## Documentation

| | |
| --- | --- |
| [Getting started](docs/getting-started.md) | from nothing to a first job, step by step, with a check after each step |
| [Tools, models and credits](docs/tools.md) | every tool and job field, which model to use for what, the credit cap, the client scripts |
| [Jobs](docs/jobs.md) | read and write jobs, what a job is kept from doing, the files a job is made of |
| [Configuration](docs/configuration.md) | every setting of the server and the runner, private NuGet feeds |
| [Troubleshooting](docs/troubleshooting.md) | what the error messages mean and what to do |
| [Development and releasing](docs/development.md) | building, the tests, running from source, cutting a release |
| [Changelog](CHANGELOG.md) | what changed in each version |

## What a job is kept from doing

In short; [Jobs](docs/jobs.md#what-no-job-can-do) has the whole list and its limits.

- Its environment is stripped of every variable whose name looks like a secret.
- Git cannot push or reach the remote, and the worker proves that with a dry-run push before
  Copilot starts.
- Deny rules block `git push`, `gh`, HTTP clients, ssh, docker, package publishing and more.
- No MCP server runs, and the repository's skills, hooks and settings for coding agents are hidden.

These stop accidents, not a determined program: a job runs as the Windows user the runner runs as.

## Development

```powershell
dotnet build
dotnet test
pwsh -NoProfile -File tests\smoke.ps1
```

See [Development and releasing](docs/development.md).

## License

[MIT](LICENSE)
