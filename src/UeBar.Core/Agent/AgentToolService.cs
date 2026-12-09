// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Text.Json.Nodes;
using UeBar.Core.Bus;
using UeBar.Core.Logging;
using UeBar.Sdk;

namespace UeBar.Core.Agent;

/// <summary>What the user allows for one tool (P3-4): off, ask every time, or always without asking.</summary>
public enum AgentToolPolicy
{
    Off,
    Ask,
    Always,
}

/// <summary>Section "agentTools" of settings.json: per assistant plugin on/off and the policies the user changed.</summary>
public sealed class AgentToolSettings
{
    public Dictionary<string, AgentConsumerSettings> Consumers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AgentConsumerSettings
{
    /// <summary>"Tools completely off" is <c>false</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Action ID → policy; only what differs from the default is kept.</summary>
    public Dictionary<string, AgentToolPolicy> Tools { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Where the policies live (the app: a section of settings.json; tests: memory).</summary>
public interface IAgentToolSettingsStore
{
    AgentToolSettings Load();

    void Save(AgentToolSettings settings);
}

public sealed class InMemoryAgentToolSettingsStore : IAgentToolSettingsStore
{
    private AgentToolSettings _settings = new();

    public AgentToolSettings Load() => _settings;

    public void Save(AgentToolSettings settings) => _settings = settings;
}

/// <summary>One line of the settings page "Tools": a described action with its policy.</summary>
public sealed record AgentToolEntry(DescribedAction Action, string ToolName, AgentToolPolicy Policy, bool Forbidden);

/// <summary>
/// The tool catalog for AI assistants (P3-4). Built from the described bus actions (<see cref="BusActionDescription"/>) only
/// when an assistant's turn asks for it – nothing runs while idle. The rules are enforced here, not in the assistant:
/// <list type="bullet">
/// <item>only tools the user did not switch off; "never" actions can not be allowed at all;</item>
/// <item>arguments are checked against the description before anything runs;</item>
/// <item>control actions ask in the chat unless "always" – and always while content of others is in the conversation;</item>
/// <item>at most <see cref="MaxControlPerMessage"/> control actions per user message;</item>
/// <item>the log has the action, the outcome and the duration – never arguments or content.</item>
/// </list>
/// </summary>
public sealed class AgentToolService
{
    /// <summary>Control actions without a new message of the user, then stop.</summary>
    public const int MaxControlPerMessage = 10;

    /// <summary>Time limit for one tool (a screenshot may wait for the user picking an area).</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Never for an assistant, whatever a plugin says (SPEC: install or trust plugins, security settings, keys and tokens,
    /// deleting files, messages to others, quitting the app). Free service calls of Home Assistant belong here too:
    /// they could send notifications or change anything.
    /// </summary>
    public static readonly IReadOnlySet<string> ForbiddenActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ha.call_service",
        "app.quit",
        "app.exit",
        "plugins.install",
        "plugins.trust",
        "settings.set",
        "bus.grant",
    };

    private static readonly string[] ForbiddenWords = ["notify", "token", "apikey", "api_key", "password", "delete_file", "install", "trust", "quit", "exit", "uninstall"];

    private readonly ModuleBus _bus;
    private readonly IAgentToolSettingsStore _store;
    private readonly IUeLogger _log;
    private readonly Lock _lock = new();

    public AgentToolService(ModuleBus bus, IAgentToolSettingsStore store, IUeLogger log)
    {
        _bus = bus;
        _store = store;
        _log = log;
    }

    /// <summary>UI language for labels ("de" → <see cref="BusActionDescription.LabelDe"/>).</summary>
    public Func<string?>? UiLanguage { get; set; }

    /// <summary>Raised when a policy or the on/off switch changed (the settings page refreshes).</summary>
    public event EventHandler? Changed;

    internal ModuleBus Bus => _bus;

    internal IUeLogger Log => _log;

    /// <summary>Is the action never allowed for an assistant (fixed list, or a word in its ID that points to one)?</summary>
    public static bool IsForbidden(string actionId) =>
        ForbiddenActions.Contains(actionId) || ForbiddenWords.Any(w => actionId.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The name an AI sees: letters, digits and "_" ("win.wifi" → "win_wifi").</summary>
    public static string ToolNameOf(string actionId)
    {
        var name = new string([.. actionId.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_')]);
        return name.Length > 64 ? name[..64] : name;
    }

    // ------------------------------------------------------------------ settings

    public bool IsEnabled(string consumerId)
    {
        lock (_lock)
        {
            return !_store.Load().Consumers.TryGetValue(consumerId, out var c) || c.Enabled;
        }
    }

    public void SetEnabled(string consumerId, bool enabled)
    {
        lock (_lock)
        {
            var settings = _store.Load();
            Consumer(settings, consumerId).Enabled = enabled;
            _store.Save(settings);
        }

        _log.Info(consumerId, $"Tools {(enabled ? "on" : "off")}");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The default: private things off, reading without asking, control with asking.</summary>
    public static AgentToolPolicy DefaultPolicy(BusActionDescription description) =>
        description.Private ? AgentToolPolicy.Off : description.Kind == AgentToolKind.Read ? AgentToolPolicy.Always : AgentToolPolicy.Ask;

    public AgentToolPolicy GetPolicy(string consumerId, DescribedAction action)
    {
        if (IsForbidden(action.ActionId))
        {
            return AgentToolPolicy.Off;
        }

        lock (_lock)
        {
            return _store.Load().Consumers.TryGetValue(consumerId, out var c) && c.Tools.TryGetValue(action.ActionId, out var policy)
                ? policy
                : DefaultPolicy(action.Description);
        }
    }

    /// <summary>Sets the policy of one tool. "Never" actions stay off – returns false then.</summary>
    public bool SetPolicy(string consumerId, string actionId, AgentToolPolicy policy)
    {
        if (IsForbidden(actionId) && policy != AgentToolPolicy.Off)
        {
            _log.Warn(consumerId, $"Tool {actionId}: may never be allowed – stays off");
            return false;
        }

        var described = _bus.GetDescribedActions().FirstOrDefault(a => string.Equals(a.ActionId, actionId, StringComparison.OrdinalIgnoreCase));
        lock (_lock)
        {
            var settings = _store.Load();
            var tools = Consumer(settings, consumerId).Tools;
            if (described is not null && policy == DefaultPolicy(described.Description))
            {
                tools.Remove(actionId);
            }
            else
            {
                tools[actionId] = policy;
            }

            _store.Save(settings);
        }

        _log.Info(consumerId, $"Tool {actionId}: {policy.ToString().ToLowerInvariant()}");
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Every described action of the running plugins with its policy (settings page), by plugin and ID.</summary>
    public IReadOnlyList<AgentToolEntry> ListTools(string consumerId) =>
    [
        .. _bus.GetDescribedActions()
            .Where(a => !string.Equals(a.OwnerModuleId, consumerId, StringComparison.OrdinalIgnoreCase) && _bus.IsModuleAvailable(a.OwnerModuleId))
            .OrderBy(a => a.OwnerModuleId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.ActionId, StringComparer.OrdinalIgnoreCase)
            .Select(a => new AgentToolEntry(a, ToolNameOf(a.ActionId), GetPolicy(consumerId, a), IsForbidden(a.ActionId))),
    ];

    /// <summary>The label of an action in the UI language.</summary>
    public string LabelOf(BusActionDescription description, string actionId)
    {
        var german = string.Equals(UiLanguage?.Invoke(), "de", StringComparison.OrdinalIgnoreCase);
        return (german ? description.LabelDe : null) ?? description.Label ?? description.LabelDe ?? actionId;
    }

    // ------------------------------------------------------------------ sessions

    /// <summary>
    /// The tools of one turn of <paramref name="consumerId"/>'s conversation; null when tools are off for it. The catalog is
    /// read now (only the allowed tools) and does not change during the turn – a policy switched off later is still
    /// checked at every call.
    /// </summary>
    public IAgentToolSession? CreateSession(string consumerId, IAgentToolChat chat, CancellationToken turn)
    {
        if (!IsEnabled(consumerId))
        {
            return null;
        }

        var tools = new List<(AgentTool Tool, DescribedAction Action)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ListTools(consumerId).Where(e => e.Policy != AgentToolPolicy.Off && !e.Forbidden))
        {
            if (!names.Add(entry.ToolName))
            {
                continue; // two IDs map to the same name – the first wins
            }

            tools.Add((new AgentTool(entry.ToolName, entry.Action.OwnerModuleId, entry.Action.Description.Summary, AgentToolSchema.Of(entry.Action.Description), entry.Action.Description.Kind), entry.Action));
        }

        return new AgentToolSession(this, consumerId, chat, tools, turn);
    }

    /// <summary>Undo of a done step (the user clicked "Undo") – runs the undo action of the same plugin.</summary>
    public async Task<bool> UndoAsync(string consumerId, string actionLabel, BusUndo undo, CancellationToken cancellationToken)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await _bus.InvokeAsHostAsync(consumerId, undo.ActionId, undo.Arguments, CallTimeout, cancellationToken).ConfigureAwait(false);
        _log.Info(consumerId, $"Tool {actionLabel}: undo {(result.Success ? "done" : $"failed ({result.Error})")} in {clock.ElapsedMilliseconds} ms");
        return result.Success;
    }

    private static AgentConsumerSettings Consumer(AgentToolSettings settings, string consumerId)
    {
        if (!settings.Consumers.TryGetValue(consumerId, out var consumer))
        {
            consumer = new AgentConsumerSettings();
            settings.Consumers[consumerId] = consumer;
        }

        return consumer;
    }
}

/// <summary>What the user decided about a tool step.</summary>
public sealed record AgentToolDecision(bool Approved, bool AlwaysAllow = false);

/// <summary>The chat a tool session shows its steps in (the core's answer window session).</summary>
public interface IAgentToolChat
{
    /// <summary>Content of others is in the conversation (images, marked text, pins, a tool result with content).</summary>
    bool ContainsContent { get; }

    /// <summary>A tool brought content of others into the conversation.</summary>
    void MarkContent();

    /// <summary>Shows a step; <paramref name="ask"/> = with "Run" / "Reject" (and "always allow" when <paramref name="allowAlways"/>).</summary>
    string AddStep(string title, AgentToolKind kind, bool ask, bool allowAlways);

    /// <summary>Waits for "Run" / "Reject" of an asked step; cancelled = rejected.</summary>
    Task<AgentToolDecision> WaitForDecisionAsync(string stepId, CancellationToken cancellationToken);

    /// <summary>The step's outcome; <paramref name="undo"/> gives it an "Undo" button.</summary>
    void FinishStep(string stepId, AgentStepOutcome outcome, string? detail = null, Func<CancellationToken, Task<bool>>? undo = null);
}

public enum AgentStepOutcome
{
    Running,
    Done,
    Failed,
    Rejected,
    Stopped,
}
