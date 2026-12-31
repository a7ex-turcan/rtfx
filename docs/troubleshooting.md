# Troubleshooting

Start with two questions, asked in Claude Code:

- "What is the rtfx status?" calls `status`: is the runner up, which version, how many jobs.
- "Show the rtfx logs of that job" calls `logs`: the end of the worker's log, Copilot's last
  messages and the last commands it ran.

| what you see | what it means, and what to do |
| --- | --- |
| "The runner ... is not running: its last heartbeat is ... old" | Nobody is logged on at the worker, or the task was stopped. Log on there and run `install-task.ps1`. The task comes back by itself at the next logon. |
| "The runner ... has never written a heartbeat" | The runner is not installed in that folder, or `RTFX_ROOT` (`remoteRoot`) names another one. |
| The tools say the worker does not answer over ssh | Try `ssh -o BatchMode=yes <worker> "pwsh -NoProfile -Command Get-Date"`. It has to print the date without asking anything: key login, and `pwsh` on the worker's PATH. |
| A job fails within seconds | `logs(job_id)`. Usually Copilot is not signed in in the desktop session (run `copilot` there and sign in), the repository is not under `reposRoot`, or the branch or commit does not exist on the worker. |
| "origin/main does not exist in ..." | Jobs start from `origin/main` unless told otherwise. Name the branch with `base`. |
| A write job is refused: "there is no checkout of ... to take the commit identity from" | Your machine's checkout `<localRepos>\<repo>` is missing, or has no `user.name` and `user.email` in its git config. |
| `done`, but `nearCreditCap` | The job hit its cap and may have stopped early. Raise `max_credits` or split the brief. |
| A read job reports "Permission denied because no interactive user response was available" | Copilot wanted an approval. The command is not on the allow list (add it with `allow_tools`), or it redirects output (`2>&1`, `> file`), which read mode always refuses. |
| `dotnet restore` gets 401 or 403 from a private feed | 401: the feed variables are missing on the worker or the task was not restarted since they were set. 403: the account has no read access to that feed repository; if another account has, name it in `feedAccounts`. `result.json` lists the sources that were given credentials under `feedSources`, and the worker's log (`logs`) says which variable each one's user came from. See [Private NuGet feeds](configuration.md#private-nuget-feeds). |
| `fetch` refuses the branch name | It exists locally and the job's branch does not continue it. Pass another `branch`. |
| `fetch` says the base commit is missing | Your checkout is behind the worker's. `git fetch` in it and try again. |
| No heartbeat after a change to the runner's `config.json` | A bad setting stops the runner as it starts and is logged in `<root>\runner.log` (for example a misspelt key, or restricting `agents` without `copilot` while leaving `defaultAgent` at its default `copilot`). Check `runner.log` or run `pwsh -NoProfile -File <root>\runner.ps1` by hand, fix `config.json`, and run `install-task.ps1` again. |
| rtfx is listed as failed in `claude mcp list` | Run `rtfx.exe mcp` by hand. A `config.json` it cannot accept is reported on the first line (`rtfx: ...`). Without the .NET 10 runtime, Windows says so instead. |
| The tools are missing in Claude Code, or still the old version | Run `/mcp` and reconnect rtfx. After replacing `rtfx.exe` the server has to be restarted to load it. |
| `rtfx.exe` cannot be replaced during an update | A Claude Code session is running it. Disconnect rtfx in `/mcp` or close that session, then unpack again. |
| The smoke test fails on waits | Its waits assume git starts in well under a second. On a loaded machine, run it again. |

Updating and removing rtfx: see
[Getting started](getting-started.md#updating-and-removing).
