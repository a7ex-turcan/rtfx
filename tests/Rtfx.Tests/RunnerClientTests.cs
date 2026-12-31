using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Rtfx.Runner;

namespace Rtfx.Tests;

public sealed class RunnerClientTests : IDisposable
{
    private readonly FakeRunner _runner = new();
    private static CancellationToken None => TestContext.Current.CancellationToken;

    public void Dispose() => _runner.Dispose();

    // ---------- health ----------

    [Fact]
    public async Task A_fresh_heartbeat_means_the_runner_is_up()
    {
        _runner.Heartbeat(TimeSpan.FromSeconds(4));

        var health = await _runner.Client.HealthAsync(None);

        Assert.True((bool)health["running"]!);
        Assert.Equal("9.9.9", (string?)health["version"]);
        Assert.Equal(1, (int)health["jobsRunning"]!);
        Assert.Equal(2, (int)health["jobsQueued"]!);
        Assert.False(health.ContainsKey("problem"));
    }

    [Fact]
    public async Task A_stale_heartbeat_says_the_runner_is_down_and_how_to_start_it()
    {
        _runner.Heartbeat(TimeSpan.FromHours(3));

        var health = await _runner.Client.HealthAsync(None);

        Assert.False((bool)health["running"]!);
        Assert.Contains("is not running", (string)health["problem"]!);
        Assert.Contains("3 hours", (string)health["problem"]!);
        Assert.Contains("install-task.ps1", (string)health["problem"]!);
    }

    [Fact]
    public async Task No_heartbeat_at_all_says_the_runner_is_not_installed_there()
    {
        var health = await _runner.Client.HealthAsync(None);

        Assert.False((bool)health["running"]!);
        Assert.Contains("never written a heartbeat", (string)health["problem"]!);
    }

    // ---------- submit ----------

    [Fact]
    public async Task A_read_job_is_written_as_job_task_and_status()
    {
        _runner.Heartbeat(TimeSpan.Zero);

        var submitted = await _runner.Client.SubmitAsync([FakeRunner.Request("some-repo", "read")], None);

        var id = (string)submitted[0]!["job_id"]!;
        Assert.Equal("queued", (string?)submitted[0]!["state"]);
        Assert.Equal("some-repo", (string?)_runner.Read($"jobs/{id}/job.json")["repo"]);
        Assert.Equal(id, (string?)_runner.Read($"jobs/{id}/job.json")["id"]);
        Assert.Equal("Do the thing.", File.ReadAllText(_runner.PathOf($"jobs/{id}/task.md")));
        Assert.Equal("queued", (string?)_runner.Read($"jobs/{id}/status.json")["state"]);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_runner.Config.Cache, "outbox")));
    }

    [Fact]
    public async Task A_write_job_commits_as_the_local_checkout_does()
    {
        _runner.Heartbeat(TimeSpan.Zero);
        _runner.Checkout("demo", "Some One", "some.one@example.invalid");

        var submitted = await _runner.Client.SubmitAsync([FakeRunner.Request("demo")], None);

        var job = _runner.Read($"jobs/{(string)submitted[0]!["job_id"]!}/job.json");
        Assert.Equal("Some One", (string?)job["gitName"]);
        Assert.Equal("some.one@example.invalid", (string?)job["gitEmail"]);
    }

    [Fact]
    public async Task A_write_job_without_a_local_checkout_is_refused_before_anything_is_sent()
    {
        _runner.Heartbeat(TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<InvalidRequestException>(() => _runner.Client.SubmitAsync([FakeRunner.Request("demo")], None));

        Assert.Contains("no checkout of demo", error.Message);
        Assert.Empty(Directory.GetDirectories(_runner.PathOf("jobs")));
    }

    [Fact]
    public async Task Nothing_is_submitted_while_the_runner_is_down()
    {
        _runner.Heartbeat(TimeSpan.FromMinutes(30));

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.SubmitAsync([FakeRunner.Request("some-repo", "read")], None));

        Assert.Contains("is not running", error.Message);
        Assert.Empty(Directory.GetDirectories(_runner.PathOf("jobs")));
    }

    // ---------- wait ----------

    [Fact]
    public async Task Wait_returns_at_once_when_every_job_has_ended()
    {
        _runner.Status("one", "done", status => status["credits"] = 1.5);
        _runner.Status("two", "failed", status => status["error"] = "it broke");

        var waited = await _runner.Client.WaitAsync(["one", "two"], TimeSpan.FromSeconds(30), None);

        Assert.True((bool)waited["all_done"]!);
        Assert.Equal("done", (string?)waited["jobs"]![0]!["state"]);
        Assert.Equal(1.5, (double)waited["jobs"]![0]!["credits"]!);
        Assert.Equal("it broke", (string?)waited["jobs"]![1]!["error"]);
    }

    [Fact]
    public async Task Wait_reads_the_index_before_asking_for_each_job()
    {
        _runner.Write("index.json", new JsonObject { ["jobs"] = new JsonArray(new JsonObject { ["id"] = "listed", ["state"] = "done", ["repo"] = "demo" }) });

        var waited = await _runner.Client.WaitAsync(["listed"], TimeSpan.FromSeconds(30), None);

        Assert.True((bool)waited["all_done"]!);
        Assert.Equal("demo", (string?)waited["jobs"]![0]!["repo"]);
    }

    [Fact]
    public async Task Wait_gives_up_at_the_timeout_and_says_what_is_still_going()
    {
        _runner.Heartbeat(TimeSpan.Zero);
        _runner.Status("slow", "running");
        _runner.Status("quick", "done");

        var waited = await _runner.Client.WaitAsync(["slow", "quick"], TimeSpan.FromMilliseconds(200), None);

        Assert.False((bool)waited["all_done"]!);
        Assert.Equal(1, (int)waited["still_going"]!);
        Assert.Equal("running", (string?)waited["jobs"]![0]!["state"]);
        Assert.False(waited.ContainsKey("runner"));
    }

    [Fact]
    public async Task Wait_points_at_a_stopped_runner_when_jobs_are_left()
    {
        _runner.Heartbeat(TimeSpan.FromHours(1));
        _runner.Status("stuck", "queued");

        var waited = await _runner.Client.WaitAsync(["stuck"], TimeSpan.Zero, None);

        Assert.Contains("is not running", (string)waited["runner"]!["problem"]!);
    }

    [Fact]
    public async Task Wait_sees_a_job_end_while_it_waits()
    {
        _runner.Status("soon", "running");
        var finishing = Task.Run(async () =>
        {
            await Task.Delay(700);
            _runner.Status("soon", "done");
        }, None);

        var waited = await _runner.Client.WaitAsync(["soon"], TimeSpan.FromSeconds(30), None);
        await finishing;

        Assert.True((bool)waited["all_done"]!);
    }

    [Fact]
    public async Task An_unknown_job_is_reported_not_waited_for()
    {
        var waited = await _runner.Client.WaitAsync(["nope"], TimeSpan.FromSeconds(30), None);

        Assert.Equal("unknown", (string?)waited["jobs"]![0]!["state"]);
        Assert.True((bool)waited["all_done"]!);
    }

    // ---------- result and diff ----------

    [Fact]
    public async Task A_result_is_digested_with_the_report_and_without_the_bookkeeping()
    {
        _runner.Write("jobs/j1/result.json", new JsonObject
        {
            ["id"] = "j1", ["state"] = "done", ["repo"] = "demo", ["mode"] = "write", ["credits"] = 1.13, ["finalMessage"] = "## Summary\nDone.",
            ["envStripped"] = new JsonArray("BB_TOKEN"), ["sessionId"] = "abc", ["exitCode"] = 0,
            ["commits"] = new JsonArray(new JsonObject { ["hash"] = "h", ["subject"] = "s" }), ["warnings"] = new JsonArray(),
            ["guards"] = new JsonObject { ["pushBlocked"] = true },
        });

        var digest = RunnerClient.Digest(await _runner.Client.ResultAsync("j1", None));

        Assert.Equal("j1", (string?)digest["job_id"]);
        Assert.Equal("## Summary\nDone.", (string?)digest["report"]);
        Assert.Equal(1.13, (double)digest["credits"]!);
        Assert.True((bool)digest["guards"]!["pushBlocked"]!);
        Assert.False(digest.ContainsKey("envStripped"));
        Assert.False(digest.ContainsKey("sessionId"));
        Assert.False(digest.ContainsKey("finalMessage"));
    }

    [Fact]
    public async Task Submit_refuses_an_agent_that_the_runners_heartbeat_does_not_enable()
    {
        _runner.Write("heartbeat.json", new JsonObject
        {
            ["at"] = FakeRunner.Stamp(DateTime.UtcNow), ["pid"] = 1, ["version"] = "9.9.9", ["host"] = "fake",
            ["agents"] = new JsonArray("copilot"), ["running"] = new JsonArray(), ["queued"] = 0, ["maxConcurrent"] = 3,
        });

        var req = Rtfx.Jobs.JobRequest.Parse(
            new JsonObject { ["task"] = "do it", ["repo"] = "demo", ["mode"] = "read", ["agent"] = "agy" },
            _runner.Config);

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.SubmitAsync([req], None));

        Assert.Contains("does not enable agent 'agy'", error.Message);
    }

    [Fact]
    public async Task Digest_includes_agent_and_claude_cost_fields()
    {
        _runner.Write("jobs/c1/result.json", new JsonObject
        {
            ["id"] = "c1", ["state"] = "done", ["repo"] = "demo", ["mode"] = "read", ["agent"] = "claude",
            ["model"] = "claude-sonnet-5-5", ["costUsd"] = 0.0425, ["maxBudgetUsd"] = 5.0, ["finalMessage"] = "ok",
        });

        var digest = RunnerClient.Digest(await _runner.Client.ResultAsync("c1", None));

        Assert.Equal("claude", (string?)digest["agent"]);
        Assert.Equal(0.0425, (double)digest["costUsd"]!);
        Assert.Equal(5.0, (double)digest["maxBudgetUsd"]!);
    }

    [Fact]
    public async Task Older_runner_without_agents_in_heartbeat_refuses_claude_and_agy_jobs_and_models()
    {
        _runner.Heartbeat(TimeSpan.Zero);

        var claudeReq = Rtfx.Jobs.JobRequest.Parse(
            new JsonObject { ["task"] = "do it", ["repo"] = "demo", ["mode"] = "read", ["agent"] = "claude" },
            _runner.Config);
        var submitErr = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.SubmitAsync([claudeReq], None));
        Assert.Contains("does not advertise multi-agent support", submitErr.Message);

        var modelsErr = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.ModelsAsync(refresh: true, None, agent: "agy"));
        Assert.Contains("does not advertise multi-agent support", modelsErr.Message);

        // Copilot still works against an older runner.
        var submitted = await _runner.Client.SubmitAsync([FakeRunner.Request("demo", "read")], None);
        Assert.Single(submitted);
    }

    [Fact]
    public async Task Fetch_on_same_machine_runner_sharing_localRepos_marks_keep_branch_for_default_branch()
    {
        var (checkout, head) = FinishedWriteJob("same1");
        _runner.Heartbeat(TimeSpan.Zero, agents: ["copilot", "claude", "agy"], reposRoot: _runner.Repos);
        // Simulate the runner having created rtfx/same1 directly in this checkout.
        FakeRunner.Git(checkout, "fetch", "--no-tags", "--quiet", _runner.PathOf("jobs/same1/result.bundle"), "refs/heads/rtfx/same1:refs/heads/rtfx/same1");

        var outcome = await _runner.Client.FetchAsync("same1", null, None);

        Assert.True((bool)outcome["already_there"]!);
        Assert.Contains("keep the branch", (string)outcome["note"]!);
        Assert.Contains("keep-branch", File.ReadAllText(_runner.PathOf("jobs/same1/fetched")));
        Assert.Equal(head, FakeRunner.Git(checkout, "rev-parse", "rtfx/same1"));
    }

    [Fact]
    public async Task Fetch_on_same_machine_runner_with_custom_branch_does_not_mark_keep_branch()
    {
        FinishedWriteJob("same2");
        _runner.Heartbeat(TimeSpan.Zero, agents: ["copilot", "claude", "agy"], reposRoot: _runner.Repos);

        await _runner.Client.FetchAsync("same2", "my-custom-branch", None);

        Assert.DoesNotContain("keep-branch", File.ReadAllText(_runner.PathOf("jobs/same2/fetched")));
    }

    [Fact]
    public async Task Partial_fan_out_failure_returns_already_queued_job_ids()
    {
        using var secondary = new FakeRunner();
        _runner.Heartbeat(TimeSpan.Zero, agents: ["copilot"]);
        secondary.Heartbeat(TimeSpan.Zero, agents: ["agy"]);

        var primaryTarget = new AgentTarget(".", _runner.Root.Replace('\\', '/'), "test-model");
        var secondaryTarget = new AgentTarget("bad-host", secondary.Root.Replace('\\', '/'), "gemini-4-neon-high");
        var config = new RtfxConfig(
            RemoteHost: ".",
            RemoteRoot: _runner.Root.Replace('\\', '/'),
            LocalRepos: _runner.Repos,
            Cache: _runner.Config.Cache,
            DefaultModel: "test-model",
            Agents: new Dictionary<string, AgentTarget> { ["agy"] = secondaryTarget });

        var failingUpload = new FailingTransport(new LocalTransport(secondary.Root, null), failUpload: true);
        var client = new RunnerClient(config, [
            new RunnerEndpoint(primaryTarget, new LocalTransport(_runner.Root, null), ["copilot", "claude"]),
            new RunnerEndpoint(secondaryTarget, failingUpload, ["agy"]),
        ]);

        var requests = new[]
        {
            Rtfx.Jobs.JobRequest.Parse(new JsonObject { ["task"] = "one", ["repo"] = "demo", ["mode"] = "read", ["agent"] = "copilot" }, config),
            Rtfx.Jobs.JobRequest.Parse(new JsonObject { ["task"] = "two", ["repo"] = "demo", ["mode"] = "read", ["agent"] = "agy" }, config),
        };

        var submitted = await client.SubmitAsync(requests, None);

        Assert.Equal(2, submitted.Count);
        Assert.Equal("queued", (string?)submitted[0]!["state"]);
        Assert.NotNull(submitted[0]!["job_id"]);
        Assert.Equal("not_submitted", (string?)submitted[1]!["state"]);
        Assert.Contains("upload boom", (string)submitted[1]!["error"]!);
    }

    [Fact]
    public async Task Unreachable_runner_during_job_lookup_throws_instead_of_reporting_missing()
    {
        _runner.Heartbeat(TimeSpan.Zero, agents: ["agy"]);
        _runner.Status("local-job", "done");

        var localTarget = new AgentTarget(".", _runner.Root.Replace('\\', '/'), null);
        var downTarget = new AgentTarget("offline-box", "C:/rtfx", "test-model");
        var config = new RtfxConfig(
            RemoteHost: ".",
            RemoteRoot: _runner.Root.Replace('\\', '/'),
            LocalRepos: _runner.Repos,
            Cache: _runner.Config.Cache,
            DefaultModel: "test-model",
            DefaultAgent: "agy",
            Agents: new Dictionary<string, AgentTarget> { ["copilot"] = downTarget });

        var downTransport = new FailingTransport(null, failAll: true);
        var client = new RunnerClient(config, [
            new RunnerEndpoint(localTarget, new LocalTransport(_runner.Root, null), ["claude", "agy"]),
            new RunnerEndpoint(downTarget, downTransport, ["copilot"]),
        ]);

        // Job on the healthy local runner is still found.
        var found = await client.StatusAsync("local-job", None);
        Assert.Equal("done", (string?)found!["state"]);

        // Job not on the local runner while remote is unreachable throws instead of returning null/unknown.
        var err = await Assert.ThrowsAsync<RunnerUnreachableException>(() => client.StatusAsync("remote-job", None));
        Assert.Contains("offline-box", err.Message);
    }

    [Fact]
    public async Task Multi_status_reports_unreachable_runner_without_failing_healthy_runners_or_retrying_twice()
    {
        _runner.Heartbeat(TimeSpan.Zero, agents: ["agy"]);
        _runner.Write("index.json", new JsonObject
        {
            ["jobs"] = new JsonArray(
                new JsonObject { ["id"] = "valid-1", ["state"] = "done" },
                new JsonObject { ["id"] = "../../escape", ["state"] = "done" }),
        });

        var localTarget = new AgentTarget(".", _runner.Root.Replace('\\', '/'), null);
        var downTarget = new AgentTarget("offline-box", "C:/rtfx", "test-model");
        var config = new RtfxConfig(
            RemoteHost: ".",
            RemoteRoot: _runner.Root.Replace('\\', '/'),
            LocalRepos: _runner.Repos,
            Cache: _runner.Config.Cache,
            DefaultModel: "test-model",
            DefaultAgent: "agy",
            Agents: new Dictionary<string, AgentTarget> { ["copilot"] = downTarget });

        var downTransport = new FailingTransport(null, failAll: true);
        var client = new RunnerClient(config, [
            new RunnerEndpoint(localTarget, new LocalTransport(_runner.Root, null), ["claude", "agy"]),
            new RunnerEndpoint(downTarget, downTransport, ["copilot"]),
        ]);

        var (runners, jobs) = await client.MultiStatusAsync(None);

        Assert.Equal(2, runners.Count);
        Assert.True((bool)runners[0]!["running"]!);
        Assert.False((bool)runners[1]!["running"]!);
        Assert.Contains("offline-box", (string)runners[1]!["problem"]!);
        Assert.Equal(1, downTransport.DownloadCalls); // checked heartbeat once, skipped index.json
        Assert.Equal(2, jobs.Count);
        Assert.True(File.Exists(Path.Combine(_runner.Config.Cache, "jobs", "valid-1", "target.txt")));
        Assert.False(File.Exists(Path.Combine(_runner.Config.Cache, "escape", "target.txt")));
    }

    [Fact]
    public async Task Wait_across_two_runners_returns_healthy_jobs_when_one_runner_is_unreachable()
    {
        _runner.Heartbeat(TimeSpan.Zero, agents: ["claude", "agy"]);
        _runner.Status("local-done", "done");

        var localTarget = new AgentTarget(".", _runner.Root.Replace('\\', '/'), null);
        var downTarget = new AgentTarget("offline-box", "C:/rtfx", "test-model");
        var config = new RtfxConfig(
            RemoteHost: ".",
            RemoteRoot: _runner.Root.Replace('\\', '/'),
            LocalRepos: _runner.Repos,
            Cache: _runner.Config.Cache,
            DefaultModel: "test-model",
            DefaultAgent: "agy",
            Agents: new Dictionary<string, AgentTarget> { ["copilot"] = downTarget });

        // Pre-seed routing hint for the remote job (as if fan_out submitted both before the worker went offline).
        var hintDir = Directory.CreateDirectory(Path.Combine(_runner.Config.Cache, "jobs", "remote-job")).FullName;
        File.WriteAllText(Path.Combine(hintDir, "target.txt"), downTarget.TargetKey);

        var downTransport = new FailingTransport(null, failAll: true);
        var client = new RunnerClient(config, [
            new RunnerEndpoint(localTarget, new LocalTransport(_runner.Root, null), ["claude", "agy"]),
            new RunnerEndpoint(downTarget, downTransport, ["copilot"]),
        ]);

        var waited = await client.WaitAsync(["local-done", "remote-job"], TimeSpan.FromSeconds(30), None);

        Assert.False((bool)waited["all_done"]!);
        Assert.Equal(1, (int)waited["still_going"]!);
        Assert.Equal("done", (string?)waited["jobs"]![0]!["state"]);
        Assert.Equal("unreachable", (string?)waited["jobs"]![1]!["state"]);
        Assert.Contains("offline-box", (string)waited["jobs"]![1]!["error"]!);
        Assert.False((bool)waited["runner"]!["running"]!);
        Assert.Contains("offline-box", (string)waited["runner"]!["problem"]!);
    }

    [Fact]
    public async Task Wait_preserves_done_job_in_group_when_later_status_download_on_same_runner_throws()
    {
        using var secondary = new FakeRunner();
        _runner.Heartbeat(TimeSpan.Zero, agents: ["agy"]);
        secondary.Heartbeat(TimeSpan.Zero, agents: ["copilot"]);
        secondary.Write("index.json", new JsonObject
        {
            ["jobs"] = new JsonArray(new JsonObject { ["id"] = "remote-done", ["state"] = "done" }),
        });

        var localTarget = new AgentTarget(".", _runner.Root.Replace('\\', '/'), null);
        var remoteTarget = new AgentTarget("flaky-box", secondary.Root.Replace('\\', '/'), "test-model");
        var config = new RtfxConfig(
            RemoteHost: ".",
            RemoteRoot: _runner.Root.Replace('\\', '/'),
            LocalRepos: _runner.Repos,
            Cache: _runner.Config.Cache,
            DefaultModel: "test-model",
            DefaultAgent: "agy",
            Agents: new Dictionary<string, AgentTarget> { ["copilot"] = remoteTarget });

        foreach (var id in new[] { "remote-done", "remote-unlisted" })
        {
            var hintDir = Directory.CreateDirectory(Path.Combine(_runner.Config.Cache, "jobs", id)).FullName;
            File.WriteAllText(Path.Combine(hintDir, "target.txt"), remoteTarget.TargetKey);
        }

        // index.json download succeeds (recording remote-done as 'done'), then direct status.json read for remote-unlisted throws.
        var flakyTransport = new FailingTransport(new LocalTransport(secondary.Root, null), failPathSubstring: "remote-unlisted/status.json");
        var client = new RunnerClient(config, [
            new RunnerEndpoint(localTarget, new LocalTransport(_runner.Root, null), ["claude", "agy"]),
            new RunnerEndpoint(remoteTarget, flakyTransport, ["copilot"]),
        ]);

        var waited = await client.WaitAsync(["remote-done", "remote-unlisted"], TimeSpan.FromSeconds(30), None);

        Assert.False((bool)waited["all_done"]!);
        Assert.Equal(1, (int)waited["still_going"]!);
        Assert.Equal("done", (string?)waited["jobs"]![0]!["state"]);
        Assert.Equal("unreachable", (string?)waited["jobs"]![1]!["state"]);
    }

    private sealed class FailingTransport(IRunnerTransport? inner, bool failAll = false, bool failUpload = false, string? failPathSubstring = null) : IRunnerTransport
    {
        public int DownloadCalls { get; private set; }

        public Task UploadFileAsync(string localPath, string relative, CancellationToken cancellationToken) =>
            failAll || failUpload ? throw new RunnerException("upload boom") : inner!.UploadFileAsync(localPath, relative, cancellationToken);

        public Task UploadDirectoriesAsync(IReadOnlyList<string> localDirectories, string relativeParent, CancellationToken cancellationToken) =>
            failAll || failUpload ? throw new RunnerException("upload boom") : inner!.UploadDirectoriesAsync(localDirectories, relativeParent, cancellationToken);

        public Task<bool> DownloadAsync(string relative, string localPath, CancellationToken cancellationToken)
        {
            DownloadCalls++;
            if (failAll || (failPathSubstring is not null && relative.Contains(failPathSubstring, StringComparison.Ordinal)))
            {
                throw new RunnerUnreachableException("cannot reach offline-box");
            }

            return inner!.DownloadAsync(relative, localPath, cancellationToken);
        }

        public Task<string> RunScriptAsync(string script, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            failAll ? throw new RunnerUnreachableException("cannot reach offline-box") : inner!.RunScriptAsync(script, arguments, cancellationToken);
    }

    [Fact]
    public async Task Asking_for_the_result_of_a_running_job_says_it_is_running()
    {
        _runner.Status("busy", "running");

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.ResultAsync("busy", None));

        Assert.Contains("has no result yet: it is running", error.Message);
    }

    [Fact]
    public async Task Asking_for_a_job_that_does_not_exist_says_so()
    {
        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.ResultAsync("nope", None));
        Assert.Contains("has no job nope", error.Message);
    }

    [Fact]
    public async Task The_diff_comes_from_the_patch_file_whole_or_by_path()
    {
        const string patch = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n+a\ndiff --git a/dir/b.txt b/dir/b.txt\n--- a/dir/b.txt\n+++ b/dir/b.txt\n@@ -1 +1 @@\n+b\n";
        _runner.WriteText("jobs/j2/result.patch", patch);

        Assert.Equal(patch, await _runner.Client.DiffAsync("j2", null, None));
        Assert.StartsWith("diff --git a/dir/b.txt", await _runner.Client.DiffAsync("j2", "dir", None));
    }

    [Fact]
    public async Task A_read_job_has_no_diff_and_the_message_says_why()
    {
        _runner.Write("jobs/j3/result.json", new JsonObject { ["id"] = "j3", ["state"] = "done", ["mode"] = "read" });

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.DiffAsync("j3", null, None));

        Assert.Contains("it was a read job", error.Message);
    }

    // ---------- abort and discard ----------

    [Fact]
    public async Task Discard_leaves_the_marker_the_runner_looks_for()
    {
        _runner.Status("old", "done");

        var outcome = await _runner.Client.DiscardAsync("old", None);

        Assert.True((bool)outcome["discarded"]!);
        Assert.Contains("discarded", File.ReadAllText(_runner.PathOf("jobs/old/fetched")));
    }

    [Fact]
    public async Task A_running_job_cannot_be_discarded()
    {
        _runner.Status("busy", "running");

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.DiscardAsync("busy", None));

        Assert.Contains("abort it first", error.Message);
        Assert.False(File.Exists(_runner.PathOf("jobs/busy/fetched")));
    }

    [Fact]
    public async Task Abort_of_a_job_that_has_ended_changes_nothing()
    {
        _runner.Status("over", "done");

        var outcome = await _runner.Client.AbortAsync("over", None);

        Assert.Contains("already ended", (string)outcome["note"]!);
        Assert.False(File.Exists(_runner.PathOf("jobs/over/cancel")));
    }

    // ---------- fetch ----------

    /// <summary>A finished write job as the runner leaves it: a bundle of one commit on rtfx/job, and the result describing it.</summary>
    private (string Checkout, string Head) FinishedWriteJob(string id)
    {
        var checkout = _runner.Checkout("demo");
        var baseCommit = FakeRunner.Git(checkout, "rev-parse", "HEAD");
        // The job's work is made in a second clone, standing in for the worktree on the other machine.
        var elsewhere = Path.Combine(_runner.Home, "elsewhere");
        FakeRunner.Git(_runner.Home, "clone", "--quiet", checkout, elsewhere);
        FakeRunner.Git(elsewhere, "checkout", "--quiet", "-b", $"rtfx/{id}");
        File.WriteAllText(Path.Combine(elsewhere, "added.txt"), "added by the job\n");
        FakeRunner.Git(elsewhere, "add", "added.txt");
        FakeRunner.Git(elsewhere, "-c", "user.name=Job", "-c", "user.email=job@example.invalid", "commit", "--quiet", "-m", "Add a file");
        var head = FakeRunner.Git(elsewhere, "rev-parse", "HEAD");
        var bundle = _runner.PathOf($"jobs/{id}/result.bundle");
        Directory.CreateDirectory(Path.GetDirectoryName(bundle)!);
        FakeRunner.Git(elsewhere, "bundle", "create", bundle, $"{baseCommit}..refs/heads/rtfx/{id}");

        _runner.Status(id, "done");
        _runner.Write($"jobs/{id}/result.json", new JsonObject
        {
            ["id"] = id, ["state"] = "done", ["repo"] = "demo", ["mode"] = "write", ["baseCommit"] = baseCommit, ["headCommit"] = head,
            ["commits"] = new JsonArray(new JsonObject { ["hash"] = head, ["subject"] = "Add a file" }),
            ["bundle"] = new JsonObject
            {
                ["file"] = "result.bundle", ["ref"] = $"refs/heads/rtfx/{id}",
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(bundle))),
            },
        });
        return (checkout, head);
    }

    [Fact]
    public async Task Fetch_adds_the_branch_and_touches_nothing_else()
    {
        var (checkout, head) = FinishedWriteJob("w1");

        var outcome = await _runner.Client.FetchAsync("w1", null, None);

        Assert.Equal("rtfx/w1", (string?)outcome["branch"]);
        Assert.False((bool)outcome["already_there"]!);
        Assert.Equal(head, FakeRunner.Git(checkout, "rev-parse", "rtfx/w1"));
        Assert.Equal("main", FakeRunner.Git(checkout, "symbolic-ref", "--short", "HEAD"));
        Assert.Equal("", FakeRunner.Git(checkout, "status", "--porcelain"));
        Assert.False(File.Exists(Path.Combine(checkout, "added.txt")));
        Assert.Contains("fetched", File.ReadAllText(_runner.PathOf("jobs/w1/fetched")));
    }

    [Fact]
    public async Task Fetch_can_give_the_branch_another_name()
    {
        var (checkout, head) = FinishedWriteJob("w2");

        var outcome = await _runner.Client.FetchAsync("w2", "feature/from-copilot", None);

        Assert.Equal("feature/from-copilot", (string?)outcome["branch"]);
        Assert.Equal(head, FakeRunner.Git(checkout, "rev-parse", "feature/from-copilot"));
        Assert.Throws<InvalidOperationException>(() => FakeRunner.Git(checkout, "rev-parse", "--verify", "--quiet", "refs/heads/rtfx/w2"));
    }

    [Fact]
    public async Task Fetch_refuses_a_branch_that_already_exists_elsewhere()
    {
        var (checkout, _) = FinishedWriteJob("w3");
        FakeRunner.Git(checkout, "branch", "rtfx/w3", "main");
        var before = FakeRunner.Git(checkout, "rev-parse", "rtfx/w3");

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.FetchAsync("w3", null, None));

        Assert.Contains("already has a branch rtfx/w3", error.Message);
        Assert.Equal(before, FakeRunner.Git(checkout, "rev-parse", "rtfx/w3"));
        Assert.False(File.Exists(_runner.PathOf("jobs/w3/fetched")));
    }

    [Fact]
    public async Task Fetching_twice_is_harmless()
    {
        FinishedWriteJob("w4");
        await _runner.Client.FetchAsync("w4", null, None);

        var again = await _runner.Client.FetchAsync("w4", null, None);

        Assert.True((bool)again["already_there"]!);
    }

    [Fact]
    public async Task A_damaged_bundle_is_not_fetched()
    {
        var (checkout, _) = FinishedWriteJob("w5");
        File.AppendAllText(_runner.PathOf("jobs/w5/result.bundle"), "garbage");

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.FetchAsync("w5", null, None));

        Assert.Contains("arrived damaged", error.Message);
        Assert.Throws<InvalidOperationException>(() => FakeRunner.Git(checkout, "rev-parse", "--verify", "--quiet", "refs/heads/rtfx/w5"));
    }

    [Fact]
    public async Task A_job_without_a_bundle_says_why_there_is_nothing_to_fetch()
    {
        _runner.Write("jobs/w6/result.json", new JsonObject
        {
            ["id"] = "w6", ["state"] = "done", ["repo"] = "demo", ["warnings"] = new JsonArray("the branch has no commits beyond its base, so there is no bundle"),
        });

        var error = await Assert.ThrowsAsync<RunnerException>(() => _runner.Client.FetchAsync("w6", null, None));

        Assert.Contains("nothing to fetch", error.Message);
        Assert.Contains("no commits", error.Message);
    }

    // ---------- transport ----------

    [Theory]
    [InlineData("scp: C:/rtfx/jobs/x/result.json: No such file or directory", true)]
    [InlineData("The system cannot find the file specified.", true)]
    [InlineData("ssh: connect to host rtfx-worker port 22: Connection timed out", false)]
    public void A_missing_file_is_told_apart_from_a_failed_connection(string stderr, bool missing)
    {
        Assert.Equal(missing, ScpTransport.Missing().IsMatch(stderr));
        Assert.Equal(!missing, ScpTransport.ConnectionTrouble().IsMatch(stderr));
    }

    [Theory]
    [InlineData("logs.ps1", "-Id", true)]
    [InlineData("logs.ps1", "x; Remove-Item y", false)]
    [InlineData("logs.ps1", "$(whoami)", false)]
    [InlineData("../logs.ps1", "-Id", false)]
    [InlineData("logs.sh", "-Id", false)]
    public void Only_plain_arguments_reach_a_runner_script(string script, string argument, bool allowed)
    {
        if (allowed)
        {
            RunnerTransport.CheckScriptArguments(script, [argument]);
        }
        else
        {
            Assert.Throws<RunnerException>(() => RunnerTransport.CheckScriptArguments(script, [argument]));
        }
    }
}
