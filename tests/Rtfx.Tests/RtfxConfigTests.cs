namespace Rtfx.Tests;

public sealed class RtfxConfigTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rtfx-config-" + Guid.NewGuid().ToString("N")[..8]);

    public RtfxConfigTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string File(string content)
    {
        var file = Path.Combine(_folder, RtfxConfig.FileName);
        System.IO.File.WriteAllText(file, content);
        return file;
    }

    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.FirstOrDefault(variable => variable.Name == name).Value;

    [Fact]
    public void Without_a_file_or_variables_the_defaults_name_no_real_machine()
    {
        var config = RtfxConfig.FromEnvironment(Environment(), Path.Combine(_folder, "absent.json"));

        Assert.Equal("rtfx-worker", config.RemoteHost);
        Assert.Equal("C:/rtfx", config.RemoteRoot);
        Assert.EndsWith(Path.Combine("source", "repos"), config.LocalRepos);
        Assert.Equal("gpt-6-luna", config.DefaultModel);
        Assert.Equal("copilot", config.DefaultAgent);
        Assert.Null(config.RunnerScripts);
        Assert.Single(config.DistinctTargets());
    }

    [Fact]
    public void The_file_overrides_the_defaults()
    {
        var file = File("""
            {
              // where the runner is
              "remoteHost": "box",
              "remoteRoot": "E:\\runner\\root\\",
              "localRepos": "D:\\Repos",
              "cache": "D:\\Cache",
              "defaultModel": "some-model",
            }
            """);

        var config = RtfxConfig.FromEnvironment(Environment(), file);

        Assert.Equal("box", config.RemoteHost);
        Assert.Equal("E:/runner/root", config.RemoteRoot);
        Assert.Equal(@"D:\Repos", config.LocalRepos);
        Assert.Equal(@"D:\Cache", config.Cache);
        Assert.Equal("some-model", config.DefaultModel);
    }

    [Fact]
    public void A_variable_overrides_the_file()
    {
        var file = File("""{ "remoteHost": "box", "localRepos": "D:\\Repos" }""");

        var config = RtfxConfig.FromEnvironment(Environment(("RTFX_HOST", "other"), ("RTFX_ROOT", "E:/r")), file);

        Assert.Equal("other", config.RemoteHost);
        Assert.Equal("E:/r", config.RemoteRoot);
        Assert.Equal(@"D:\Repos", config.LocalRepos);
    }

    [Theory]
    [InlineData("""{ "remoteHots": "box" }""", "unknown setting 'remoteHots'")]
    [InlineData("""{ "remoteHost": 5 }""", "'remoteHost' must be a string")]
    [InlineData("""{ "remoteHost": "" }""", "'remoteHost' must be a string")]
    [InlineData("""{ "defaultAgent": "codex" }""", "not a known agent")]
    [InlineData("""{ "agents": { "codex": {} } }""", "unknown agent 'codex'")]
    [InlineData("""{ "agents": { "agy": { "bogus": "x" } } }""", "unknown setting 'bogus'")]
    [InlineData("""{ "agents": "nope" }""", "'agents' must be a JSON object")]
    [InlineData("""["box"]""", "must hold a JSON object")]
    [InlineData("""{ "remoteHost": """, "is not valid JSON")]
    public void A_file_that_is_wrong_is_refused_with_the_reason(string content, string expected)
    {
        var file = File(content);

        var error = Assert.Throws<InvalidOperationException>(() => RtfxConfig.FromEnvironment(Environment(), file));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Per_agent_targets_route_each_agent_and_group_distinct_runners()
    {
        var file = File("""
            {
              "remoteHost": "copilot-box",
              "remoteRoot": "C:/rtfx",
              "defaultAgent": "agy",
              "agents": {
                "agy": { "remoteHost": ".", "remoteRoot": "D:\\rtfx-local", "defaultModel": "gemini-4-neon-high" },
                "claude": { "remoteHost": ".", "remoteRoot": "D:/rtfx-local", "defaultModel": "sonnet" }
              }
            }
            """);

        var config = RtfxConfig.FromEnvironment(Environment(), file);

        Assert.Equal("agy", config.DefaultAgent);
        Assert.Equal("copilot-box", config.TargetFor("copilot").RemoteHost);
        Assert.Equal("gpt-6-luna", config.TargetFor("copilot").DefaultModel);
        Assert.Equal(".", config.TargetFor("agy").RemoteHost);
        Assert.Equal("D:/rtfx-local", config.TargetFor("agy").RemoteRoot);
        Assert.Equal("gemini-4-neon-high", config.TargetFor("agy").DefaultModel);
        Assert.Equal("sonnet", config.TargetFor("claude").DefaultModel);

        var targets = config.DistinctTargets();
        Assert.Equal(2, targets.Count);
        Assert.Equal(["copilot"], targets[0].Agents);
        Assert.Equal(["claude", "agy"], targets[1].Agents);
    }

    [Fact]
    public void Default_agent_can_be_overridden_by_environment_variable()
    {
        var file = File("""{ "defaultAgent": "copilot" }""");

        var config = RtfxConfig.FromEnvironment(Environment(("RTFX_DEFAULT_AGENT", "claude")), file);

        Assert.Equal("claude", config.DefaultAgent);
    }

    [Fact]
    public void Agents_without_top_level_remoteHost_only_configures_those_agents()
    {
        var file = File("""
            {
              "agents": {
                "claude": { "remoteHost": ".", "remoteRoot": "C:/rtfx-local" },
                "agy": { "remoteHost": ".", "remoteRoot": "C:/rtfx-local" }
              }
            }
            """);

        var config = RtfxConfig.FromEnvironment(Environment(), file);

        Assert.Equal("claude", config.DefaultAgent);
        var targets = config.DistinctTargets();
        Assert.Single(targets);
        Assert.Equal(".", targets[0].Target.RemoteHost);
        Assert.Equal(["claude", "agy"], targets[0].Agents);
        Assert.Throws<InvalidRequestException>(() => config.TargetFor("copilot"));
    }
}
