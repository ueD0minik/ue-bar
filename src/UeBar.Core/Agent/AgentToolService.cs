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
    /// <summary>Owner of the core's own tools (P3-5: wait, plan) on the bus and on the settings page.</summary>
    public const string HostId = "assistant";

    public const string WaitAction = "agent.wait";
    public const string ScheduleAction = "agent.schedule";

    /// <summary>Longest pause of the tool "wait".</summary>
    public const int MaxWaitSeconds = 60;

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

    public AgentToolService(ModuleBus bus, IAgentToolSettingsStore store, IUeLogger log, TimeProvider? time = null, string? scheduleMarkerFile = null)
    {
        _bus = bus;
        _store = store;
        _log = log;
        Time = time ?? TimeProvider.System;
        PublishCoreTools(bus.For(HostId));
        Scheduler = new AgentScheduler(this, scheduleMarkerFile);
    }

    /// <summary>P3-5: actions planned for later (through the Timer plugin).</summary>
    public AgentScheduler Scheduler { get; }

    /// <summary>The clock (tests: a fake one).</summary>
    public TimeProvider Time { get; }

    /// <summary>The time zone of "at 18:00" (the PC's).</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;

    /// <summary>Shows a notification (the app: the notification hub) – the outcome of a planned action.</summary>
    public Action<UeNotification>? Notify { get; set; }

    /// <summary>Display name of an assistant plugin ("Claude") for timer names and notifications.</summary>
    public Func<string, string?>? DisplayName { get; set; }

    internal string ConsumerName(string consumerId) =>
        DisplayName?.Invoke(consumerId) is { Length: > 0 } name ? name : consumerId.Length > 0 ? char.ToUpperInvariant(consumerId[0]) + consumerId[1..] : consumerId;

    /// <summary>
    /// The core's own tools (P3-5). They run inside the tool session (they need the conversation); on the bus they only
    /// exist so that the settings page lists them with a policy like every tool.
    /// </summary>
    private static void PublishCoreTools(IModuleBus bus)
    {
        static Task<JsonNode?> OnlyForAssistants(BusCall call, CancellationToken ct) =>
            throw new InvalidOperationException("Only an assistant's tool session runs this action");

        bus.PublishDescribedAction(WaitAction, OnlyForAssistants, new BusActionDescription(
            $"Wait a few seconds before the next tool (at most {MaxWaitSeconds} s), e.g. Wi-Fi on, wait 5 s, Wi-Fi off. For longer times use agent_schedule.",
            AgentToolKind.Read)
        {
            Label = Localization.CoreText.T.Get("ToolLabel_Wait", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = Localization.CoreText.T.Get("ToolLabel_Wait", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters = [new("seconds", AgentParameterType.Integer, "Seconds to wait") { Required = true, Minimum = 1, Maximum = MaxWaitSeconds }],
            DescribeCall = args => Localization.CoreText.T.Format("Agent_Wait", args?["seconds"]?.ToJsonString() ?? "?"),
        });
        bus.PublishDescribedAction(ScheduleAction, OnlyForAssistants, new BusActionDescription(
            "Run other tools later (after a delay or at a time of day, at most 24 h ahead) – also several at once, with delay 0 = now. "
            + "The user approves the whole plan once; the planned steps show as timers and run even if the chat is closed.",
            AgentToolKind.Control)
        {
            Label = Localization.CoreText.T.Get("ToolLabel_Schedule", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = Localization.CoreText.T.Get("ToolLabel_Schedule", System.Globalization.CultureInfo.GetCultureInfo("de")),
        });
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
        description.Private ? AgentToolPolicy.Off
        : description.Kind == AgentToolKind.Read && !description.AskByDefault ? AgentToolPolicy.Always
        : AgentToolPolicy.Ask;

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
    public IAgentToolSession? CreateSession(string consumerId, IAgentToolChat chat, CancellationToken turn, AgentTurnScope? scope = null, bool roleToolsOnly = false)
    {
        scope ??= new AgentTurnScope();
        if (!IsEnabled(consumerId))
        {
            return null;
        }

        var tools = new List<(AgentTool Tool, DescribedAction Action)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ListTools(consumerId).Where(e => e.Policy != AgentToolPolicy.Off && !e.Forbidden && scope.Offers(e.Action) && (!roleToolsOnly || scope.IsRoleTool(e.Action))))
        {
            if (!names.Add(entry.ToolName))
            {
                continue; // two IDs map to the same name – the first wins
            }

            var schema = entry.Action.ActionId == ScheduleAction ? AgentToolSchema.Schedule : AgentToolSchema.Of(entry.Action.Description);
            tools.Add((new AgentTool(entry.ToolName, entry.Action.OwnerModuleId, entry.Action.Description.Summary, schema, entry.Action.Description.Kind), entry.Action));
        }

        return new AgentToolSession(this, consumerId, chat, tools, turn, scope) { RoleToolsOnly = roleToolsOnly };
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

    /// <summary>
    /// P3-5: the images of the conversation with their IDs ("img1" …) – the user's attachments (registered when first
    /// asked) and pictures of tools. Memory only, forgotten with the conversation.
    /// </summary>
    IReadOnlyList<AgentChatImage> Images { get; }

    /// <summary>P3-5: a picture of a tool gets an ID of this conversation.</summary>
    string RegisterImage(byte[] png, string origin);

    /// <summary>P3-5: a small preview in the step (a screenshot of a tool).</summary>
    void SetStepImage(string stepId, byte[] png);

    /// <summary>A tool brought content of others into the conversation.</summary>
    void MarkContent();

    /// <summary>Shows a step; <paramref name="ask"/> = with "Run" / "Reject" (and "always allow" when <paramref name="allowAlways"/>).</summary>
    string AddStep(string title, AgentToolKind kind, bool ask, bool allowAlways);

    /// <summary>Waits for "Run" / "Reject" of an asked step; cancelled = rejected.</summary>
    Task<AgentToolDecision> WaitForDecisionAsync(string stepId, CancellationToken cancellationToken);

    /// <summary>The step's outcome; <paramref name="undo"/> gives it an "Undo" button.</summary>
    void FinishStep(string stepId, AgentStepOutcome outcome, string? detail = null, Func<CancellationToken, Task<bool>>? undo = null);
}

/// <summary>An image of the conversation (P3-5): its ID for the tools, where it came from (English, for the AI).</summary>
public sealed record AgentChatImage(string Id, string Origin, byte[] Png);

public enum AgentStepOutcome
{
    Running,
    Done,
    Failed,
    Rejected,
    Stopped,
}
