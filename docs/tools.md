# Tools, models and credits

Contents: [The tools](#the-tools) · [The usual flow](#the-usual-flow) ·
[Models and credits](#models-and-credits) · [By hand: the client scripts](#by-hand-the-client-scripts)

## The tools

The MCP server gives Claude Code or Antigravity CLI (`agy`) eleven tools.

| tool | what it does |
| --- | --- |
| `delegate(task, repo, agent?, mode?, base?, commit?, model?, effort?, max_credits?, max_budget_usd?, timeout_min?, ticket?, allow_tools?, wait_seconds?)` | starts one job and returns its id; with `wait_seconds` it waits and includes the result if the job ended in time |
| `fan_out(jobs[])` | starts up to 40 jobs (possibly targeting different agents), each with delegate's fields; all are checked before any is submitted |
| `wait(job_ids[], timeout_s?)` | returns when every job has ended or the time is up, with each job's state (with multiple runners, a job on an offline runner is reported as `unreachable` rather than failing the whole call) |
| `status(job_id?)` | one job, or the runner(s)' health and the recent jobs |
| `logs(job_id, tail?)` | the end of the worker's log, the agent's last messages and its last commands |
| `result(job_id)` | the final report, credits/cost/tokens, commits, changed files, diffstat, guards and warnings |
| `diff(job_id, path?)` | the job's change as a patch, whole or for one path, before any fetch |
| `fetch(job_id, branch?)` | adds the job's branch to the local checkout; checks nothing out, and refuses a name that is taken |
| `abort(job_id)` | stops a job; a write job keeps the work it had done |
| `discard(job_id)` | drops an unwanted job's worktree and branch now |
| `models(agent?, refresh?)` | the models the chosen agent offers (`copilot` with credit prices, `agy` from `agy models`, `claude` tier aliases) |

The fields of a job:

| field | default | meaning |
| --- | --- | --- |
| `task` | required | the brief, in full, any length |
| `repo` | required | the repository's folder name |
| `agent` | `defaultAgent` (`copilot`) | which coding agent runs the job: `copilot`, `claude`, or `agy` |
| `mode` | `write` | `write`: work on a new branch and commit. `read`: change nothing; builds and tests are still allowed |
| `base` | `main` | the branch to start from, read as `origin/<base>` |
| `commit` | none | an exact commit to start from instead, such as a pull request's head; the worker's checkout must have it |
| `model` | `gpt-6-luna` for Copilot; CLI default for Claude/`agy` unless configured | a model id from `models` for the chosen agent |
| `effort` | `medium` | `none`, `minimal`, `low`, `medium`, `high`, `xhigh` or `max` (`claude`: `low`..`max`; `agy`: `none`, `low`..`max`; `copilot`: all) |
| `max_credits` | 60 (Copilot only) | Copilot credit cap, 30 to 200; rejected on `claude`/`agy` jobs |
| `max_budget_usd` | none (Claude only) | optional Claude spend cap in USD (up to 100); rejected on `copilot`/`agy` jobs |
| `timeout_min` | 45 | the runner stops the job after this long, at most 240 |
| `ticket` | none | write jobs: a key such as `ABC-123`; every commit subject then starts `ABC-123: ` |
| `allow_tools` | none | read jobs: extra commands to allow beyond the default list, as `shell(cargo test)` (translated for Claude and `agy`) or native rules |

A job nobody will pick up is not queued: when the runner's heartbeat is more than two minutes old,
`delegate` says the runner is down and how to start it. When the worker does not answer over ssh,
the tools say that instead.

## The usual flow

```text
delegate   (or fan_out for several)
wait
result     the report, the commits, the warnings
diff       the change, before anything touches your checkout
fetch      or discard
```

Jobs take minutes. `delegate` returns at once with the job queued, so Claude can do other work and
call `wait` later. `wait` running out of time is not an error: it says how many jobs are still
going, and can be called again.

A job's report and its diff are another model's output. Review them the way you would review a
colleague's work.

## Models and credits

Copilot bills in AI credits; one credit is 0.01 USD. `models` lists what it offers, with prices in
credits per million tokens.

| | default | limits |
| --- | --- | --- |
| model | `gpt-6-luna` (`RTFX_DEFAULT_MODEL`) | any id from `models` |
| effort | `medium` | `none`, `minimal`, `low`, `medium`, `high`, `xhigh`, `max` |
| credit cap | 60 | 30 (Copilot's minimum) to 200 (`maxCreditsPerJob`) |
| timeout | 45 minutes | up to 240 (`maxTimeoutMin`) |

The cap is soft. At nine tenths of it Copilot makes the next model call the last and takes the
tools away, so a job can end as `done` with its work cut short. Such a job is flagged
`nearCreditCap`: read its result with that in mind, and raise the cap or split the brief.

What has worked, from running the same tasks on several models:

- **Coding jobs: `gpt-6-luna`, medium effort.** It was correct on every task tried and the cheapest
  by far: a small fix costs one to five credits.
- **A wide change: improve the brief before reaching for a bigger model.** What separated answers
  from the real fix was knowledge the ticket did not state. Name the status codes, the headers, what
  gets logged, and every endpoint the fault touches.
- **A second opinion on a wide change: `claude-sonnet-5.5`.**
- **Reviews: `gpt-6.2-astra`, read mode, high effort, a cap of 150.** It is not the model for coding
  at medium effort under a tight cap: it spent 73 of 75 credits on a small fix.

`models` prints the list the runner keeps in `models.json`. Copilot has no command that lists its
models with prices, but it logs the catalog it downloads at debug level. So the runner, when asked,
runs one tiny prompt with a debug log, takes the catalog out of it, and deletes the log in the same
step, because a debug log can hold request headers. The list is refreshed when it is more than
seven days old.

## By hand: the client scripts

`client/` holds PowerShell scripts that do the same operations without Claude Code, from a clone of
this repository. They read `client\config.json` if it exists (`remoteHost`, `remoteRoot`,
`localRepos`, `cache`), then `RTFX_HOST`, `RTFX_ROOT`, `RTFX_LOCAL_REPOS` and `RTFX_CACHE`. The
defaults are in `client\lib.ps1`. Each prints JSON.

```powershell
pwsh -NoProfile -File client\submit.ps1 -Repo <repo> -TaskFile brief.md -Ticket ABC-123 -MaxCredits 60
pwsh -NoProfile -File client\submit.ps1 -Repo <repo> -Agent agy -Model gemini-4-neon-high -TaskFile brief.md
pwsh -NoProfile -File client\submit.ps1 -Repo <repo> -Agent claude -MaxBudgetUsd 5 -Mode read -Task 'What does the README cover?'
pwsh -NoProfile -File client\wait.ps1   -Id <id>                 # exit 0 done, 2 ended otherwise, 3 still going
pwsh -NoProfile -File client\result.ps1 -Id <id> [-Report]
pwsh -NoProfile -File client\fetch.ps1  -Id <id> -Target <local checkout>
pwsh -NoProfile -File client\abort.ps1  -Id <id>
pwsh -NoProfile -File client\discard.ps1 -Id <id>                # work not wanted: drop its worktree and branch now
pwsh -NoProfile -File client\models.ps1 [-Agent copilot|claude|agy] [-Refresh]
```

`submit` takes the commit identity of a write job from `-GitName` and `-GitEmail`, or from the git
config of this machine's own checkout of the repository.

`fetch` downloads the bundle, checks its hash against `result.json`, checks with `git bundle verify`
that the target has the commit the job started from, fetches the branch, and writes `fetched` on the
runner. It only adds a branch: it never checks anything out, never touches the working tree, and
refuses to move a branch that already exists somewhere the bundle does not continue.

To call one tool of the MCP server itself, the way Claude Code does:

```powershell
pwsh -NoProfile -File tests\mcp-call.ps1 -Exe C:\Tools\rtfx\rtfx.exe -Tool status
pwsh -NoProfile -File tests\mcp-call.ps1 -Exe C:\Tools\rtfx\rtfx.exe -Tool wait -Arguments '{"job_ids":["<id>"],"timeout_s":900}'
```
