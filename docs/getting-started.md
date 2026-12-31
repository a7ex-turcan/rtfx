# Getting started

From nothing to a first job that comes back as a git branch. Every step ends with a check. Do not
go on until the check passes: each later step assumes the earlier ones work.

Two machines are involved:

- **the worker**: the Windows machine that has GitHub Copilot CLI. Jobs run here.
- **your machine**: the Windows machine where you use Claude Code.

The examples use these names. Use your own, but use them consistently.

| | in the examples |
| --- | --- |
| ssh name of the worker | `rtfx-worker` |
| the runner's folder on the worker (its *root*) | `C:\rtfx` |
| the worker's checkouts | `%USERPROFILE%\source\repos` |
| the MCP server's folder on your machine | `C:\Tools\rtfx` |
| your machine's checkouts | `%USERPROFILE%\source\repos` |
| a repository both machines have | `my-repo` |

`rtfx-worker`, `C:\rtfx` and `%USERPROFILE%\source\repos` are rtfx's defaults. If you keep them,
there is almost nothing to configure.

Contents: [1. Prepare the worker](#1-prepare-the-worker) ·
[2. Reach the worker from your machine](#2-reach-the-worker-from-your-machine) ·
[3. Install the runner](#3-install-the-runner) ·
[4. Install the MCP server](#4-install-the-mcp-server) ·
[5. Connect it to Claude Code](#5-connect-it-to-claude-code) ·
[6. A first job](#6-a-first-job) ·
[7. A job that changes code](#7-a-job-that-changes-code) ·
[Where to go next](#where-to-go-next) ·
[Updating and removing](#updating-and-removing)

## 1. Prepare the worker

The worker needs:

- Windows, [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows)
  (`pwsh`) and git, both on PATH.
- [GitHub Copilot CLI](https://docs.github.com/en/copilot/how-tos/set-up/install-copilot-cli),
  signed in.
- An OpenSSH server.
- A checkout of every repository you want jobs in, all under one folder.

### Copilot CLI, signed in in your desktop session

Log on to the worker's desktop, open a terminal and run `copilot`. If it asks you to sign in, do
so (`/login`), then leave it.

This matters more than it looks. Copilot's sign-in belongs to the logged-on desktop session: a
process started over ssh has no credentials and cannot run a job. That is why the runner is a
scheduled task in your desktop session and not something started over ssh, and why it only runs
while you are logged on there. Lock the screen if you like. Do not log off.

### An OpenSSH server

In an elevated PowerShell on the worker:

```powershell
Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0
Set-Service sshd -StartupType Automatic
Start-Service sshd
```

Then let your machine's public key in. For an ordinary account the key goes in
`%USERPROFILE%\.ssh\authorized_keys`; for an account in the Administrators group, Windows reads
`C:\ProgramData\ssh\administrators_authorized_keys` instead. Microsoft's guides cover both:
[install](https://learn.microsoft.com/windows-server/administration/openssh/openssh_install_firstuse),
[keys](https://learn.microsoft.com/windows-server/administration/openssh/openssh_keymanagement).

### The repositories

Clone each repository into one folder, for example `%USERPROFILE%\source\repos\my-repo`. A job
names a repository by its folder name.

At the start of every job the worker runs `git fetch origin` in that checkout, in your desktop
session, so the fetch has to work there without asking for anything. The repository also needs
whatever it takes to build and test it on this machine, because a job is told to verify its work.

**Check**, in a terminal on the worker's desktop:

```powershell
pwsh -NoProfile -Command '$PSVersionTable.PSVersion.Major'            # 7
git -C "$HOME\source\repos\my-repo" fetch origin                      # no prompt, no error
copilot                                                               # opens without asking you to sign in
```

## 2. Reach the worker from your machine

Your machine needs `ssh`, `scp` and `git` on PATH (Windows ships the first two; `Get-Command ssh`
tells you). rtfx never asks for a password: it runs ssh with `BatchMode=yes`, so a prompt of any
kind is a failure. Log in with a key, and if the key has a passphrase, keep it in `ssh-agent`.

Give the worker a name in `%USERPROFILE%\.ssh\config` on your machine:

```text
Host rtfx-worker
  HostName worker-pc.example
  User you
  IdentityFile ~/.ssh/id_ed25519
```

**Check**, on your machine:

```powershell
ssh -o BatchMode=yes rtfx-worker "pwsh -NoProfile -Command Get-Date"
```

It has to print the worker's date and time and ask nothing. If it does not, fix that first. The
usual causes: the key is not in the right `authorized_keys` file, the passphrase is not in the
agent, or `pwsh` is not on the PATH that ssh sessions get on the worker.

## 3. Install the runner

On the worker, download `rtfx-runner-<version>.zip` and its `.sha256` file from the
[latest release](https://github.com/a7ex-turcan/rtfx/releases/latest), with the browser or with
`gh`, then unpack it into the root:

```powershell
gh release download --repo a7ex-turcan/rtfx --pattern 'rtfx-runner-*'
$zip = Get-Item rtfx-runner-*.zip
(Get-FileHash $zip -Algorithm SHA256).Hash -eq (Get-Content "$zip.sha256").Split(' ')[0]    # True
Expand-Archive $zip -DestinationPath C:\rtfx -Force
```

The root holds everything the runner owns: its scripts, the jobs, their worktrees and the logs.

If the worker's checkouts are not in `%USERPROFILE%\source\repos`, say where they are in
`C:\rtfx\config.json`:

```json
{ "reposRoot": "D:\\Repos" }
```

Then start the runner, still on the worker, in your desktop session:

```powershell
pwsh -NoProfile -File C:\rtfx\install-task.ps1
```

This registers the scheduled task `\rtfx\rtfx runner` for your user and starts it. The task
starts again at every logon, and comes back within five minutes if the runner dies.

**Check.** The command ends by printing the task's state and the runner's first heartbeat:

```text
\rtfx\rtfx runner  state=Running  lastResult=267009
heartbeat: {
  "at": "2026-11-30T08:50:54Z",
  "pid": 36160,
  "version": "0.3.2",
  "host": "WORKER-PC",
  "running": [],
  "queued": 0,
  "maxConcurrent": 3
}
```

`lastResult=267009` is Task Scheduler's code for "the task is running", which is what you want.
If it says `no heartbeat yet`, run `pwsh -NoProfile -File C:\rtfx\runner.ps1` by hand to see why
the runner stops; a misspelt name in `config.json` is the usual reason.

## 4. Install the MCP server

On your machine. The server needs the .NET 10 runtime: `dotnet --list-runtimes` has to show a
`Microsoft.NETCore.App 10.` line. If it does not, install the
[.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
gh release download --repo a7ex-turcan/rtfx --pattern 'rtfx-server-*'
$zip = Get-Item rtfx-server-*.zip
(Get-FileHash $zip -Algorithm SHA256).Hash -eq (Get-Content "$zip.sha256").Split(' ')[0]    # True
Expand-Archive $zip -DestinationPath C:\Tools\rtfx -Force
```

If you kept every default from the table at the top, there is nothing to configure. Otherwise put
your values in `C:\Tools\rtfx\config.json`, and leave out the ones that match the defaults:

```json
{
  "remoteHost": "rtfx-worker",
  "remoteRoot": "C:/rtfx",
  "localRepos": "D:\\Repos"
}
```

`remoteHost` is the ssh name from step 2, `remoteRoot` the runner's root from step 3, and
`localRepos` the folder holding your machine's own checkouts. That folder matters for jobs that
change code: such a job commits under the git identity of `<localRepos>\<repo>`, and its branch is
later added to that checkout. The folder names have to be the same on both machines.

**Check:**

```powershell
C:\Tools\rtfx\rtfx.exe version      # 0.3.2
```

## 5. Connect it to Claude Code or Antigravity CLI (`agy`)

### Claude Code

```powershell
claude mcp add --scope user rtfx -- C:\Tools\rtfx\rtfx.exe mcp
```

`--scope user` makes the tools available in every project. Leave it out to add them only to the
project you are in.

**Check:** `claude mcp list` should list `rtfx` as connected.

### Antigravity CLI (`agy`)

```powershell
agy mcp add rtfx -- C:\Tools\rtfx\rtfx.exe mcp
```

(Or add `rtfx` under `mcpServers` in `~/.gemini/config/mcp_config.json`.)

**Check:** `agy mcp list` should list `rtfx` (or run `/mcp` inside `agy`).

If either client reports rtfx as failed, run `C:\Tools\rtfx\rtfx.exe mcp` by hand: a `config.json`
it cannot accept is reported on the first line (`rtfx: ...`). When it prints nothing and waits, the
server is fine; stop it with Ctrl+C.

Then start Claude Code or `agy` and ask:

```text
Use rtfx to check the runner's status.
```

Claude calls `status`, and the answer has to say that the runner is running:

```json
{
  "runner": {
    "host": "rtfx-worker",
    "running": true,
    "heartbeatAgeSec": 3,
    "version": "0.3.2",
    "jobsRunning": 0,
    "jobsQueued": 0,
    "maxConcurrent": 3
  },
  "jobs_listed": 0,
  "jobs_known": 0,
  "jobs": []
}
```

If `running` is false, the `problem` field next to it says what is wrong and how to fix it.

## 6. A first job

Start with a *read* job: it changes nothing, costs little, and proves the whole path. Ask Claude:

```text
Use rtfx to run a read job in my-repo: what does the README cover, and does the project build?
```

What happens, tool by tool:

```text
delegate(repo: "my-repo", mode: "read",
         task: "Summarise what the README covers. Then run the build and report whether it passes ...")
  -> { "job_id": "20261130-091500-ab12", "state": "queued", "repo": "my-repo", "mode": "read",
       "model": "gpt-6-luna", "next": "Queued. Call wait with this job_id, then result." }

wait(job_ids: ["20261130-091500-ab12"])
  -> { "all_done": true, "still_going": 0,
       "jobs": [ { "job_id": "20261130-091500-ab12", "state": "done", "credits": 0.4, ... } ] }

result(job_id: "20261130-091500-ab12")
  -> Copilot's report, the credits spent, any warnings
```

On the worker, the runner fetched `origin`, made a throwaway worktree of `origin/main`, started
Copilot in it with your brief, and removed the worktree when Copilot was done.

A small job costs from under one credit to a few. One credit is 0.01 USD, billed to the Copilot
account that is signed in on the worker.

If the job fails within seconds, ask Claude for `logs` of that job. The usual reasons:

- Copilot is not signed in in the worker's desktop session (step 1).
- The repository is not a folder under the worker's `reposRoot` (step 3).
- The repository has no `main` branch. Jobs start from `origin/main` unless the brief says
  otherwise, so name the branch: "... in my-repo, from the master branch".

## 7. A job that changes code

A *write* job is the default. It works on a new branch in its own worktree and commits there.
Nothing reaches your machine until you ask for it, and no job can push.

Your machine needs its own checkout of the repository for this, at `<localRepos>\my-repo`, with
`user.name` and `user.email` set in its git config. The job commits as that identity.

```text
Use rtfx to add unit tests for the date parser in my-repo. Ticket ABC-123.
```

```text
delegate(repo: "my-repo", ticket: "ABC-123",
         task: "Add unit tests for DateParser.Parse covering ... Done means: dotnet test passes ...")
  -> { "job_id": "20261130-093000-cd34", "state": "queued", ... }

wait(job_ids: ["20261130-093000-cd34"], timeout_s: 900)
  -> done, 2.3 credits

result(job_id: "20261130-093000-cd34")
  -> Copilot's report, the commits, the changed files, the guards, any warnings

diff(job_id: "20261130-093000-cd34")
  -> the change as a patch, read before anything touches your checkout

fetch(job_id: "20261130-093000-cd34")
  -> { "checkout": "C:\\Users\\you\\source\\repos\\my-repo", "branch": "rtfx/20261130-093000-cd34",
       "commits": 2, "note": "The branch was added and nothing was checked out. ..." }
```

`fetch` only adds a branch to your checkout. It checks nothing out and never touches your working
tree. Reviewing, merging and pushing the branch are yours to do:

```powershell
git -C "$HOME\source\repos\my-repo" log --oneline main..rtfx/20261130-093000-cd34
```

A job whose work you do not want is dropped with `discard` ("discard that rtfx job"). An unfetched
job's worktree and branch are otherwise kept on the worker for seven days.

### Writing the brief

The job cannot ask anything back. Claude writes the brief, and it is worth telling Claude what a
good one holds:

- what to do, and where in the repository;
- what done means;
- how to verify it: the build and test commands, and what has to pass;
- what the ticket leaves unsaid: the status codes, the headers, the cases that must keep working.

When a job comes back wrong, the missing piece was usually in the brief, not in the model.

## Where to go next

- [Tools, models and credits](tools.md): every tool, which model to use for what, and how the
  credit cap behaves.
- [Jobs](jobs.md): read and write jobs in detail, what a job is kept from doing, and the files a
  job is made of.
- [Configuration](configuration.md): every setting of the server and the runner, and credentials
  for private NuGet feeds.
- [Troubleshooting](troubleshooting.md): what the error messages mean.

## Updating and removing

To update, install the new release over the old one:

- On the worker: unpack the new runner zip into the root and run `install-task.ps1` again. It
  stops the running runner and starts the new one, so do it when no job is running (`status`
  shows `jobsRunning`).
- On your machine: unpack the new server zip into its folder, then reconnect the server in Claude
  Code (`/mcp`). `rtfx.exe` cannot be replaced while a Claude Code session is using it, so close
  those sessions or disconnect the server first.

Neither zip contains a `config.json`, so your settings stay. Both halves say their version:
`status` shows the runner's, `rtfx.exe version` the server's. They are released together and
should match.

To remove rtfx:

```powershell
pwsh -NoProfile -File C:\rtfx\install-task.ps1 -Remove     # on the worker: stop and unregister the task
claude mcp remove rtfx                                      # on your machine
```

Then delete the two folders.
