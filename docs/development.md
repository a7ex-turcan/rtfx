# Development and releasing

Contents: [Layout](#layout) · [Build and test](#build-and-test) ·
[Running from source](#running-from-source) · [Releasing](#releasing)

## Layout

```
runner\      the runner: PowerShell 7 scripts that live in the root on the worker
src\Rtfx\    the MCP server: .NET 10, one executable, `rtfx.exe mcp`
client\      the same operations as PowerShell scripts, without Claude Code
tests\       unit tests, the smoke test, and a stand-in for Copilot
build\       the scripts the workflows run: version, release notes, packages
docs\        this documentation
```

## Build and test

You need the .NET 10 SDK and PowerShell 7.

```powershell
dotnet build                             # warnings are errors
dotnet test                              # the MCP server: parsing, validation, the protocol, fetch
pwsh -NoProfile -File tests\smoke.ps1    # the runner, the client scripts and the MCP server together
```

The smoke test starts a real runner on a temp folder with `tests\fake-copilot.ps1` standing in for
Copilot, and drives it directly, through the client scripts, and through `rtfx mcp` over its real
protocol (build first, or that part is skipped). It checks the queue, the concurrency limit, cancel,
timeout, the stripped environment, the package feed credentials, the push guard, the hidden files,
read and write jobs, the bundle and its fetch into a second clone, a stopped write job keeping its
work, the model list, recovery after a runner restart and the janitor. It needs no worker, no
Copilot and no network.

The integration tests run real jobs on the worker and spend about one credit. They are skipped
unless asked for:

```powershell
$env:RTFX_INTEGRATION = '1'
$env:RTFX_INTEGRATION_REPO = 'my-repo'           # a repository both machines have
$env:RTFX_LOCAL_REPOS = 'C:\scratch\repos'       # a scratch folder holding a clone of it, never the real checkouts
dotnet test --filter-class Rtfx.Tests.IntegrationTests
```

`tests\mcp-call.ps1 -Tool <name> -Arguments '<json>'` calls one tool of the server by hand. It uses
the Debug build unless `-Exe` names another.

CI (`.github/workflows/ci.yml`) runs on every push and pull request to `main`, on a Windows runner:
restore, build, the unit tests, the smoke test, then the release checks below without publishing
anything.

## Running from source

The runner, from the machine that has the clone:

```powershell
ssh <worker> "pwsh -NoProfile -Command New-Item -ItemType Directory -Force C:/rtfx"
scp runner/*.ps1 <worker>:C:/rtfx/
```

then `pwsh -NoProfile -File C:\rtfx\install-task.ps1` on the worker, as in
[Getting started](getting-started.md#3-install-the-runner).

The server:

```powershell
dotnet publish src\Rtfx -c Release -o dist
dist\rtfx.exe version
claude mcp add rtfx -- <path to the clone>\dist\rtfx.exe mcp
```

`dist\` and `client\config.json` are ignored by git, so a `config.json` with your own values can
live in either.

## Releasing

The server and the runner carry one version and are released together. Pushing a tag `v<version>`
runs `.github/workflows/release.yml`, which builds, tests, packages and publishes a GitHub Release
using only the workflow's own `GITHUB_TOKEN`:

- `rtfx-server-<version>-win-x64.zip`: the MCP server, as `dotnet publish src\Rtfx -c Release` makes it
- `rtfx-runner-<version>.zip`: the runner's scripts
- a `.sha256` file next to each, in `sha256sum`'s format
- the release notes: the section of [CHANGELOG.md](../CHANGELOG.md) for that version

To cut one:

1. In `CHANGELOG.md`, move what is under `## [Unreleased]` into a new `## [<version>] - <date>`
   section, and update the links at the bottom.
2. Set the version in both `src\Rtfx\Rtfx.csproj` (`<Version>`) and `runner\lib.ps1`
   (`$RtfxVersion`).
3. Check it on your desk:

   ```powershell
   pwsh -NoProfile -File build\release-notes.ps1    # prints the notes the release will carry
   pwsh -NoProfile -File build\package.ps1          # builds the zips into artifacts\
   ```

4. Commit, push, and wait for CI to pass on `main`.
5. Tag and push the tag:

   ```powershell
   git tag v<version>
   git push origin v<version>
   ```

The release fails, and publishes nothing, when the tag is not `v` plus the project version, when
the server and the runner disagree on the version, or when `CHANGELOG.md` has no section for the
version or an empty one. A tag with a suffix, such as `v0.4.0-rc1`, is published as a pre-release.
