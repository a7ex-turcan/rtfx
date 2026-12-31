# Jobs

What a job is, what it is kept from doing, and the files it is made of.

Contents: [Read jobs and write jobs](#read-jobs-and-write-jobs) ·
[What no job can do](#what-no-job-can-do) · [Job protocol](#job-protocol)

## Read jobs and write jobs

Every job runs unattended in its own git worktree on the worker. The worker fetches `origin` first,
then cuts the worktree from `origin/<base>`, or from an exact commit when the job names one. The
brief is put in the worktree as `TASK.md`, ignored by git, and the prompt tells Copilot to read it.

A **read job** gets a detached worktree that is removed when it ends. Copilot may run what it
recognises as read-only, plus a fixed list (`readAllowTools`: git inspection, file reading,
`dotnet build`, `test` and `restore`, `pnpm install`, `test` and `run`, `node`, `python`, `pytest`,
`uv`) and whatever the job adds with `allow_tools`. Anything else is denied, since nobody is there
to approve it. Builds are on the list because they write only inside the throwaway worktree. A
command that redirects output (`2>&1`, `> file`) is always refused in a read job.

A **write job** gets a worktree on a new branch, `rtfx/<job id>` unless the job names another, and
all tools. When Copilot exits, or is stopped by a cancel or a timeout, the worker:

1. commits whatever was left uncommitted, as `<ticket>: uncommitted changes left by the agent`;
2. records in `result.json` the commits on the branch, the changed files, the diffstat, the base
   commit, and whether the worktree was clean before step 1;
3. packs `<base commit>..<branch>` into `result.bundle`.

The commits are made as the git identity of your machine's checkout of the repository, which the
MCP server reads and sends with the job.

The worktree and the branch stay on the worker until the bundle has been fetched, or seven days
pass. A job that committed nothing has nothing to fetch, so its worktree and branch go at once.

`result.json` carries warnings: a commit subject without the ticket prefix, a commit under another
identity, a Co-authored-by trailer, an em dash in a message.

Any job that spent nine tenths or more of its credit cap is flagged: `nearCreditCap` in
`result.json`, `status.json` and the index, and a warning. See
[Models and credits](tools.md#models-and-credits).

## What no job can do

- Its environment is stripped of every variable whose name looks like a secret (`stripEnv`). The
  CA settings and the package feed variables that builds need are kept by name (`keepEnv`). The
  names removed are logged, never the values.
- The exception to the strip is NuGet: for each source in the repository's `Nuget.config` whose
  host is a private feed, the worker sets `NuGetPackageSourceCredentials_<source name>` for the
  job. See [Private NuGet feeds](configuration.md#private-nuget-feeds).
- MCP servers are blocked from running or being called: Copilot switches off configured user and
  repo servers by name and denies their tools; Claude runs with
  `--safe-mode --restricted --strict-mcp-config --disable-slash-commands` (starting no user or repo
  MCP servers, plugins or hooks, confining file tools to the worktree, and ignoring user/project/local
  settings); `agy` hides workspace `.agents/mcp_config.json` (`hidePaths`), runs with
  `--no-server --disable-slash-commands`, clears `hooks`, sets `allowNonWorkspaceAccess: false`,
  and denies `mcp(*)`, `read_url(*)` and `execute_url(*)` in its per-job `--settings` file. Because
  `agy` currently has no per-session flag to skip global `~/.gemini/config/mcp_config.json`, any
  enabled global servers there may still start (with all their tool calls denied), and `result.json`
  warns when enabled global servers are configured.
- It does not see the repository's skills, commands, agents, hooks and settings for coding agents,
  nor its MCP server lists (`hidePaths`). Those are another agent's workflows. The worker marks the
  files skip-worktree and deletes them from the worktree, so git reports nothing and a write job's
  commits leave them alone. `CLAUDE.md`, `.claude/rules`, `AGENTS.md`, `GEMINI.md` and
  `.github/copilot-instructions.md` stay: they are the repository's conventions.
- Deny rules (`denyTools`) block `git push`, remotes, git config, history rewriting, `gh`, HTTP
  clients, ssh, docker, package publishing and scheduled tasks across all three backends
  (`--deny-tool` for Copilot, `--disallowedTools` for both `Bash` and `PowerShell` on Claude, and
  `permissions.deny` `command(...)` rules on `agy`). Deny rules win over every allow.
- Git itself cannot push or reach the remote, whatever command asks it to: through the job's
  environment every push URL is rewritten to one that cannot work, and git's ssh command is one
  that does not exist. The worker fetches before it sets this up.
- Before Copilot starts, the worker tries a dry-run push itself, once against each of those two
  guards. If either try gets through, the job fails and Copilot is never started. `result.json`
  records the outcome under `guards`.
- A write job's commits are made as `gitName` and `gitEmail`, also set through the environment, so
  the checkout's own config is neither used nor touched.

These stop accidents, not a determined program. A job runs as the Windows user the runner runs as,
and a job that may run `node` or `python` can do what that user can: read files outside the
worktree, read the variables the strip removed back out of the registry, reach services on the
machine's own loopback. Copilot has an OS-level sandbox (`--sandbox`) that would close this; rtfx
does not use it.

## Job protocol

A job is a folder of files, and everything the MCP server does is a file copy over `scp`. The one
remote command is a runner script that reads the end of a log. Everything lives under the runner's
root on the worker:

```
jobs\<id>\job.json       the request
jobs\<id>\task.md        the brief
jobs\<id>\status.json    queued, running, done, failed, cancelled or timeout
jobs\<id>\cancel         create this file to stop the job
jobs\<id>\<agent>.jsonl  the agent's raw output (copilot.jsonl, claude.jsonl or agy.jsonl)
jobs\<id>\result.json    final report, credits/cost/tokens, and for a write job the commits and the bundle
jobs\<id>\result.bundle  a write job's branch, as a git bundle
jobs\<id>\result.patch   the same change as text, for reading before a fetch
jobs\<id>\fetched        create this file once the bundle has been fetched
jobs\<id>\worker.log     what the worker did, including the names of the variables it removed
wt\<id>\                 the job's worktree
models.request           create this file (or models.agy.request / models.claude.request) to refresh models
models.json              Copilot models (models.agy.json for agy, models.claude.json for claude)
index.json               every job's state in one file, newest first
heartbeat.json           written by the runner every few seconds
runner.log
config.json              optional overrides, see Configuration
```

To submit a job, write `job.json` and `task.md` first and `status.json` (`{"state":"queued"}`) last.
The runner picks a job up only once its status says queued. `client\submit.ps1` does this.

`job.json`:

| field | default | meaning |
| --- | --- | --- |
| `id` | folder name | letters, digits, `-` and `_` |
| `repo` | required | folder name of a checkout under `reposRoot` |
| `base` | `main` | branch the job starts from, read as `origin/<base>` |
| `commit` | none | an exact commit to start from instead, such as a pull request's head |
| `mode` | `write` | `read` or `write` |
| `agent` | runner's `defaultAgent` (`copilot`) | `copilot`, `claude` or `agy` |
| `model` | CLI's own | model id for the chosen agent |
| `effort` | `medium` | `none`, `minimal`, `low`, `medium`, `high`, `xhigh` or `max` (checked per agent) |
| `maxCredits` | 30 (Copilot only) | Copilot AI credit cap; 30 is Copilot's minimum, 200 the runner's ceiling |
| `maxBudgetUsd` | none (Claude only) | optional Claude Code max spend in USD |
| `timeoutMin` | 45 | the runner stops the job after this long |
| `allowTools` | none | read jobs: extra Copilot allow rules, such as `shell(cargo test)`; deny rules still win |
| `gitName`, `gitEmail` | required for write | who the job's commits are made as |
| `ticket` | none | write jobs: a key such as `ABC-123`; every commit subject then starts `ABC-123: ` |
| `branch` | `rtfx/<id>` | write jobs: the new branch the job works on; it must not exist yet |

These are the runner's own defaults, for a `job.json` written by hand. The MCP server fills in its
own: see [the fields of a job](tools.md#the-tools).
