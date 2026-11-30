# Configuration

rtfx has two halves, and each has its own settings: the MCP server on your machine, and the runner
on the worker. Both work without any configuration when you keep the defaults.

Contents: [The MCP server](#the-mcp-server) · [The runner](#the-runner) ·
[Private NuGet feeds](#private-nuget-feeds)

## The MCP server

Settings come from the environment first, then from an optional `config.json` next to `rtfx.exe`,
then from the defaults.

The file is the place for a machine's own values. It is not part of a release zip, so an update
leaves it alone:

```json
{
  "remoteHost": "rtfx-worker",
  "remoteRoot": "C:/rtfx",
  "localRepos": "D:\\Repos"
}
```

The environment is for a value that differs per project. Set it with `-e NAME=value` on
`claude mcp add`, or with `env` in a project's `.mcp.json`:

```powershell
claude mcp add rtfx -e RTFX_HOST=rtfx-worker -e RTFX_LOCAL_REPOS=D:\Repos -- C:\Tools\rtfx\rtfx.exe mcp
```

```json
{
  "mcpServers": {
    "rtfx": {
      "command": "C:\\Tools\\rtfx\\rtfx.exe",
      "args": ["mcp"],
      "env": { "RTFX_HOST": "rtfx-worker", "RTFX_LOCAL_REPOS": "D:\\Repos" }
    }
  }
}
```

| variable | in `config.json` | default | meaning |
| --- | --- | --- | --- |
| `RTFX_HOST` | `remoteHost` | `rtfx-worker` | ssh host of the worker, usually an alias in `~/.ssh/config` |
| `RTFX_ROOT` | `remoteRoot` | `C:/rtfx` | the runner's root there |
| `RTFX_LOCAL_REPOS` | `localRepos` | `%USERPROFILE%\source\repos` | this machine's checkouts: a write job commits under the git identity of `<here>\<repo>`, and fetch adds the job's branch to it |
| `RTFX_DEFAULT_MODEL` | `defaultModel` | `gpt-6-luna` | the model of a job that names none |
| `RTFX_CACHE` | `cache` | `%LOCALAPPDATA%\rtfx` | downloaded results, patches and bundles |
| `RTFX_RUNNER_SCRIPTS` | | none | tests only: with `RTFX_HOST=.` the root is a local folder, and this is where the runner's scripts are |

An unknown name in the file is an error: the server says so on stderr and does not start. Run
`rtfx.exe mcp` by hand to read the message.

A job that leaves a field out gets: write mode, medium effort, 60 credits, 45 minutes.

## The runner

`config.json` in the runner's root, optional. It holds only the settings you change; the rest keep
the defaults at the top of `runner\lib.ps1`.

- An unknown name is an error, so a typo does not pass silently. It stops the runner as it starts.
- A list replaces the default list whole: to add one entry, copy the default and add to it.
- Restart the task after a change: `pwsh -NoProfile -File <root>\install-task.ps1`.

| setting | default | meaning |
| --- | --- | --- |
| `reposRoot` | `%USERPROFILE%\source\repos` | the folder holding the worker's checkouts; a job's `repo` is a folder name in it |
| `copilot` | `copilot` | the Copilot CLI command |
| `maxConcurrent` | `3` | jobs running at once; the rest wait in the queue |
| `pollSeconds` | `3` | how often the runner looks at the jobs folder and writes its heartbeat |
| `defaultEffort` | `medium` | reasoning effort of a job that names none |
| `defaultMaxCredits` | `30` | credit cap of a `job.json` that names none (the MCP server always sends one: 60) |
| `maxCreditsPerJob` | `200` | the highest cap a job may ask for |
| `defaultTimeoutMin` | `45` | minutes before the runner stops a job that names no timeout |
| `maxTimeoutMin` | `240` | the longest timeout a job may ask for |
| `worktreeDays` | `7` | days an unfetched write job keeps its worktree and branch |
| `jobDays` | `14` | days a job's folder is kept |
| `janitorMinutes` | `60` | how often the janitor runs |
| `modelsTimeoutMin` | `10` | how long a refresh of the model list may take |
| `probeModel` | `gpt-6-luna` | the model the model-list refresh talks to; it only has to answer one word |
| `stripEnv` | `*TOKEN*`, `*SECRET*`, `*PASSWORD*`, `*PASSWD*`, `*CRED*`, `*_PAT`, `*_PASS`, `*APIKEY*`, `*API_KEY*`, `ConnectionStrings__*`, `ROVO_MCP_BASIC`, `RTFQ_*` | variable names removed from every job's environment; wildcards, case-insensitive |
| `keepEnv` | `JF_USER`, `JF_PASS`, `NPM_TOKEN`, `NODE_EXTRA_CA_CERTS`, `NODE_USE_SYSTEM_CA` | names that survive the strip: the read-only package feeds and the CA settings builds need |
| `feedHosts` | `*.jfrog.io` | hosts of private NuGet feeds; a source in the repository's `Nuget.config` on one of them is given credentials |
| `feedUserVar` | `JF_USER` | the variable holding the feed user |
| `feedPassVar` | `JF_PASS` | the variable holding the feed password or token |
| `feedAccounts` | none | feeds that another account reads: a list of `{ "match", "userVar", "passVar" }`, see below |
| `denyTools` | `git push`, `remote`, `config`, `worktree`, `stash`, `rebase`, `filter-branch`, `update-ref`, `reflog`, `gc`, `submodule`; `gh`, `bb`; `curl`, `wget`, `Invoke-RestMethod`, `Invoke-WebRequest`; `ssh`, `scp`, `sftp`; `docker`, `podman`; package publishing; scheduled tasks | Copilot deny rules for every job, as `shell(...)` rules; the exact list is in `runner\lib.ps1` |
| `hidePaths` | `.claude/skills`, `.claude/commands`, `.claude/agents`, `.claude/settings.json`, `.claude/settings.local.json`, `.mcp.json`, `.github/mcp.json`, `.github/skills`, `.github/agents`, `.github/hooks`, `.github/copilot`, `.agents` | tracked files no job sees |
| `readAllowTools` | git inspection (`log`, `diff`, `show`, `status`, `blame`, `grep`, `ls-files`, `rev-parse`, `describe`, `merge-base`); file reading and listing; `dotnet build`, `test`, `restore`; `pnpm install`, `test`, `run`; `node`, `python`, `pytest`, `uv` | what a read job may run with nobody there to approve it; the exact list is in `runner\lib.ps1` |

What the strip, the deny rules and the hidden paths are for is in
[Jobs: what no job can do](jobs.md#what-no-job-can-do).

## Private NuGet feeds

A repository's `Nuget.config` names its private feeds but carries no credentials. For every source
in it whose host matches `feedHosts`, the worker hands NuGet a user and a password in the job's
environment, as `NuGetPackageSourceCredentials_<source name>`, which is the one place NuGet reads
them from the environment.

The user and the password come from two user-level environment variables on the worker, named by
`feedUserVar` and `feedPassVar`. The runner reads them from its own environment, so restart the
task after setting them. The account needs read access to every repository the sources name.

Where no single account reads every feed, name the others in `feedAccounts`, each with a pattern
for the source URLs it is for and the variables that hold its user and password:

```json
{
  "feedAccounts": [
    { "match": "*/api/nuget/v3/team-feed/*", "userVar": "TEAM_FEED_USER", "passVar": "TEAM_FEED_PASS" }
  ]
}
```

A source whose URL matches `match` (wildcards) gets that account. The first match wins, and a
source that matches none gets `feedUserVar` and `feedPassVar`.

A worker reads all of these before it strips its environment. So none of them has to be in
`keepEnv`, and a job is given credentials only for the sources its own repository names. The
values exist in the job's environment only and are never written or logged. `result.json` names
the sources under `feedSources`, and the worker's log says which variable each source's user came
from.

An account whose variables are missing costs its own sources only, and the job's result carries a
warning that names them.
