using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rtfx;

/// <summary>Where a runner for a specific agent lives and which default model it uses.</summary>
public sealed record AgentTarget(
    string RemoteHost,
    string RemoteRoot,
    string? DefaultModel,
    string? RunnerScripts = null)
{
    public bool IsLocal => RemoteHost == ".";

    public string TargetKey => $"{RemoteHost}|{RemoteRoot}";
}

/// <summary>Where the runner(s) are, where this machine keeps its checkouts, and what a job gets when the caller does not say.</summary>
/// <param name="RemoteHost">Default ssh host of the worker. "." means <paramref name="RemoteRoot"/> is a local folder (same-machine runner or tests).</param>
/// <param name="RemoteRoot">Default runner root there, with forward slashes.</param>
/// <param name="LocalRepos">The folder holding this machine's own checkouts: read for the commit identity, written by fetch.</param>
/// <param name="Cache">Where downloaded results, patches and bundles are kept.</param>
/// <param name="DefaultModel">Default model for Copilot jobs (and top-level fallback when an agent entry omits one).</param>
/// <param name="RunnerScripts">Optional override for "." hosts: where the runner's scripts are when not inside <paramref name="RemoteRoot"/>.</param>
/// <param name="DefaultAgent">Which agent runs a job that names none (copilot, claude or agy).</param>
/// <param name="Agents">Optional per-agent routing and default model overrides.</param>
public sealed record RtfxConfig(
    string RemoteHost,
    string RemoteRoot,
    string LocalRepos,
    string Cache,
    string DefaultModel,
    string? RunnerScripts = null,
    string DefaultAgent = RtfxConfig.DefaultAgentName,
    IReadOnlyDictionary<string, AgentTarget>? Agents = null,
    bool HasDefaultTarget = true)
{
    public const string DefaultAgentName = "copilot";
    public const string DefaultEffort = "medium";
    public const string DefaultMode = "write";
    public const int DefaultMaxCredits = 60;
    public const double DefaultTimeoutMin = 45;

    public static readonly string[] KnownAgents = ["copilot", "claude", "agy"];

    /// <summary>The optional settings file, looked for next to the executable.</summary>
    public const string FileName = "config.json";

    /// <summary>The scalar settings a <see cref="FileName"/> may hold, each with the variable that overrides it.</summary>
    private static readonly (string Key, string Variable)[] Settings =
    [
        ("remoteHost", "RTFX_HOST"),
        ("remoteRoot", "RTFX_ROOT"),
        ("localRepos", "RTFX_LOCAL_REPOS"),
        ("cache", "RTFX_CACHE"),
        ("defaultModel", "RTFX_DEFAULT_MODEL"),
        ("defaultAgent", "RTFX_DEFAULT_AGENT"),
    ];

    private static readonly string[] AgentSettingKeys = ["remoteHost", "remoteRoot", "defaultModel", "runnerScripts"];

    public bool IsLocal => RemoteHost == ".";

    /// <summary>The target runner and default model for <paramref name="agent"/>.</summary>
    public AgentTarget TargetFor(string agent)
    {
        if (Agents is not null && Agents.TryGetValue(agent, out var configured))
        {
            return configured;
        }

        if (!HasDefaultTarget && Agents is { Count: > 0 })
        {
            throw new InvalidRequestException($"agent '{agent}' is not configured in {FileName} (configured: {string.Join(", ", Agents.Keys)}).");
        }

        return new AgentTarget(
            RemoteHost: RemoteHost,
            RemoteRoot: RemoteRoot,
            DefaultModel: agent == "copilot" ? DefaultModel : null,
            RunnerScripts: RunnerScripts);
    }

    /// <summary>The distinct runner endpoints across configured agents, preserving order.</summary>
    public IReadOnlyList<(AgentTarget Target, IReadOnlyList<string> Agents)> DistinctTargets()
    {
        var order = new List<string>();
        var targets = new Dictionary<string, AgentTarget>(StringComparer.OrdinalIgnoreCase);
        var agentsByTarget = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> activeAgents = HasDefaultTarget || Agents is not { Count: > 0 }
            ? KnownAgents
            : KnownAgents.Where(Agents.ContainsKey);

        foreach (var agent in activeAgents)
        {
            var target = TargetFor(agent);
            if (!targets.ContainsKey(target.TargetKey))
            {
                order.Add(target.TargetKey);
                targets[target.TargetKey] = target;
                agentsByTarget[target.TargetKey] = [];
            }

            agentsByTarget[target.TargetKey].Add(agent);
        }

        return [.. order.Select(key => (targets[key], (IReadOnlyList<string>)agentsByTarget[key]))];
    }

    /// <summary>The environment first, then <paramref name="file"/> (config.json next to the executable when null), then the defaults.</summary>
    /// <exception cref="InvalidOperationException">The file is not a JSON object of known settings.</exception>
    public static RtfxConfig FromEnvironment(Func<string, string?>? read = null, string? file = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        var (fromFile, rawAgents) = ReadFile(file ?? Path.Combine(AppContext.BaseDirectory, FileName));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaults = new Dictionary<string, string>
        {
            ["remoteHost"] = "rtfx-worker",
            ["remoteRoot"] = "C:/rtfx",
            ["localRepos"] = Path.Combine(home, "source", "repos"),
            ["cache"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rtfx"),
            ["defaultModel"] = "gpt-6-luna",
            ["defaultAgent"] = DefaultAgentName,
        };

        string Setting(string key)
        {
            var variable = Settings.First(setting => setting.Key == key).Variable;
            if (read(variable) is { Length: > 0 } value)
            {
                return value;
            }

            return fromFile.TryGetValue(key, out var configured) ? configured : defaults[key];
        }

        var hasExplicitDefaultHost = read("RTFX_HOST") is { Length: > 0 } || fromFile.ContainsKey("remoteHost");
        var hasExplicitDefaultAgent = read("RTFX_DEFAULT_AGENT") is { Length: > 0 } || fromFile.ContainsKey("defaultAgent");
        var hasDefaultTarget = rawAgents.Count == 0 || hasExplicitDefaultHost;

        var remoteHost = Setting("remoteHost");
        var remoteRoot = Setting("remoteRoot").Replace('\\', '/').TrimEnd('/');
        var defaultModel = Setting("defaultModel");
        var defaultAgent = Setting("defaultAgent");
        if (!KnownAgents.Contains(defaultAgent))
        {
            throw new InvalidOperationException($"defaultAgent '{defaultAgent}' is not a known agent. Known: {string.Join(", ", KnownAgents)}.");
        }

        if (!hasDefaultTarget && !rawAgents.ContainsKey(defaultAgent))
        {
            if (hasExplicitDefaultAgent)
            {
                throw new InvalidOperationException($"defaultAgent '{defaultAgent}' is not in agents ({string.Join(", ", rawAgents.Keys)}), and no top-level remoteHost is configured.");
            }

            defaultAgent = KnownAgents.First(rawAgents.ContainsKey);
        }

        var runnerScripts = read("RTFX_RUNNER_SCRIPTS") is { Length: > 0 } scripts ? scripts : null;
        Dictionary<string, AgentTarget>? agents = null;
        if (rawAgents.Count > 0)
        {
            agents = new Dictionary<string, AgentTarget>(StringComparer.Ordinal);
            foreach (var (agentName, agentSettings) in rawAgents)
            {
                var host = agentSettings.TryGetValue("remoteHost", out var h) ? h : remoteHost;
                var root = (agentSettings.TryGetValue("remoteRoot", out var r) ? r : remoteRoot).Replace('\\', '/').TrimEnd('/');
                var model = agentSettings.TryGetValue("defaultModel", out var m) ? m : (agentName == "copilot" ? defaultModel : null);
                var agentScripts = agentSettings.TryGetValue("runnerScripts", out var s) ? s : runnerScripts;
                agents[agentName] = new AgentTarget(host, root, model, agentScripts);
            }
        }

        return new RtfxConfig(
            RemoteHost: remoteHost,
            RemoteRoot: remoteRoot,
            LocalRepos: Setting("localRepos"),
            Cache: Setting("cache"),
            DefaultModel: defaultModel,
            RunnerScripts: runnerScripts,
            DefaultAgent: defaultAgent,
            Agents: agents,
            HasDefaultTarget: hasDefaultTarget);
    }

    private static (Dictionary<string, string> Scalars, Dictionary<string, Dictionary<string, string>> Agents) ReadFile(string file)
    {
        var values = new Dictionary<string, string>();
        var agents = new Dictionary<string, Dictionary<string, string>>();
        if (!File.Exists(file))
        {
            return (values, agents);
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException($"{file} is not valid JSON: {e.Message}");
        }

        if (parsed is not JsonObject settings)
        {
            throw new InvalidOperationException($"{file} must hold a JSON object of settings.");
        }

        foreach (var (key, value) in settings)
        {
            if (key == "agents")
            {
                if (value is not JsonObject agentMap)
                {
                    throw new InvalidOperationException($"{file}: 'agents' must be a JSON object mapping agent names ({string.Join(", ", KnownAgents)}) to settings.");
                }

                foreach (var (agentName, agentNode) in agentMap)
                {
                    if (!KnownAgents.Contains(agentName))
                    {
                        throw new InvalidOperationException($"{file}: agents: unknown agent '{agentName}'. Known: {string.Join(", ", KnownAgents)}.");
                    }

                    if (agentNode is not JsonObject agentObj)
                    {
                        throw new InvalidOperationException($"{file}: agents.{agentName} must be a JSON object.");
                    }

                    var entry = new Dictionary<string, string>();
                    foreach (var (agentKey, agentVal) in agentObj)
                    {
                        if (!AgentSettingKeys.Contains(agentKey))
                        {
                            throw new InvalidOperationException($"{file}: agents.{agentName}: unknown setting '{agentKey}'. Known: {string.Join(", ", AgentSettingKeys)}.");
                        }

                        if (agentVal is not JsonValue text || !text.TryGetValue<string>(out var configured) || configured.Length == 0)
                        {
                            throw new InvalidOperationException($"{file}: agents.{agentName}.{agentKey} must be a string that is not empty.");
                        }

                        entry[agentKey] = configured;
                    }

                    agents[agentName] = entry;
                }

                continue;
            }

            if (!Settings.Any(setting => setting.Key == key))
            {
                throw new InvalidOperationException($"{file}: unknown setting '{key}'. Known: {string.Join(", ", Settings.Select(setting => setting.Key))}, agents.");
            }

            if (value is not JsonValue textValue || !textValue.TryGetValue<string>(out var scalar) || scalar.Length == 0)
            {
                throw new InvalidOperationException($"{file}: '{key}' must be a string that is not empty.");
            }

            values[key] = scalar;
        }

        return (values, agents);
    }
}
