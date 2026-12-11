// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using UeBar.Core.Bus;
using UeBar.Core.Localization;
using UeBar.Core.Logging;
using UeBar.Sdk;

namespace UeBar.Core.Agent;

/// <summary>
/// Actions an assistant planned for later (P3-5): "the light on now, and in 5 minutes my monitor off". The user approved
/// them when they were planned; they run later without another question. Every planned action is a timer of the Timer
/// plugin (name "… (Claude)", remaining time, "Stop" on its tile) – stopping the timer cancels the action. Nothing is
/// stored: the timers are transient and the actions live in memory; a small list of titles and times
/// (<see cref="MarkerFile"/>) only tells the next start what expired when ue Bar was closed.
/// </summary>
public sealed class AgentScheduler : IDisposable
{
    /// <summary>Planned actions at the same time (all assistants together).</summary>
    public const int MaxPending = 10;

    public const string TimerStartAction = "timer.start";
    public const string TimerStopAction = "timer.stop";
    public const string TimerFinishedEvent = "timer.finished";
    public const string TimerRemovedEvent = "timer.removed";

    /// <summary>The longest time ahead an action can be planned.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(24);

    /// <summary>A timer that ran out this much later than planned (standby) does not run its action any more.</summary>
    public static readonly TimeSpan LateLimit = TimeSpan.FromMinutes(5);

    private readonly AgentToolService _service;
    private readonly string? _markerFile;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Planned> _pending = new(StringComparer.Ordinal);
    private readonly List<BusSubscription> _subscriptions = [];

    public AgentScheduler(AgentToolService service, string? markerFile)
    {
        _service = service;
        _markerFile = markerFile;
        _subscriptions.Add(service.Bus.SubscribeEventAsHost(TimerFinishedEvent, e => _ = OnFinishedAsync(e)));
        _subscriptions.Add(service.Bus.SubscribeEventAsHost(TimerRemovedEvent, OnRemoved));
    }

    /// <summary>One planned action.</summary>
    public sealed record Planned(string TimerId, string Consumer, string ActionId, JsonNode? Arguments, string Title, DateTimeOffset Due);

    /// <summary>The file with titles and times of the planned actions (no arguments, no content).</summary>
    public string? MarkerFile => _markerFile;

    /// <summary>Runs after a planned action finished (tests wait for it).</summary>
    public event EventHandler<(Planned Action, bool Success)>? Ran;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count;
            }
        }
    }

    public IReadOnlyList<Planned> Pending
    {
        get
        {
            lock (_lock)
            {
                return [.. _pending.Values.OrderBy(p => p.Due)];
            }
        }
    }

    /// <summary>
    /// Starts the timer of a planned action. Throws <see cref="InvalidOperationException"/> with an English reason for the
    /// AI when it can not be planned (no Timer plugin, too many planned actions).
    /// </summary>
    public async Task<Planned> ScheduleAsync(string consumer, DescribedAction action, JsonNode? arguments, string title, TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay < TimeSpan.FromSeconds(1) || delay > Longest)
        {
            throw new InvalidOperationException("A planned action must be between 1 second and 24 hours ahead.");
        }

        lock (_lock)
        {
            if (_pending.Count >= MaxPending)
            {
                throw new InvalidOperationException($"At most {MaxPending} planned actions at the same time – wait until one ran or ask the user to stop one in the timer tile.");
            }
        }

        var name = $"{title} ({_service.ConsumerName(consumer)})";
        var start = await _service.Bus.InvokeAsHostAsync(consumer, TimerStartAction, new JsonObject
        {
            ["seconds"] = Math.Max(1, (int)Math.Round(delay.TotalSeconds)),
            ["name"] = name.Length > 60 ? name[..59] + "…" : name,
            ["transient"] = true,
            ["quiet"] = true,
        }, AgentToolService.CallTimeout, cancellationToken).ConfigureAwait(false);
        if (!start.Success || start.Value?["id"] is not JsonValue idValue || !idValue.TryGetValue<string>(out var timerId))
        {
            throw new InvalidOperationException(start.Error is BusErrorKind.NotFound or BusErrorKind.ModuleUnavailable
                ? "Planning needs the Timer plugin, which is not running. Tell the user to switch it on (Settings → Plugins)."
                : "The timer for the planned action could not be started.");
        }

        var planned = new Planned(timerId, consumer, action.ActionId, arguments?.DeepClone(), title, _service.Time.GetUtcNow() + delay);
        lock (_lock)
        {
            _pending[timerId] = planned;
        }

        WriteMarker();
        _service.Log.Info(consumer, $"Tool {action.ActionId}: planned in {Math.Round(delay.TotalSeconds)} s");
        return planned;
    }

    /// <summary>The start of ue Bar: planned actions of the last run expired – a short notice, then the list is gone.</summary>
    public void ReportExpiredFromLastRun()
    {
        if (_markerFile is null || !File.Exists(_markerFile))
        {
            return;
        }

        List<MarkerEntry> expired = [];
        try
        {
            expired = JsonSerializer.Deserialize<List<MarkerEntry>>(File.ReadAllText(_markerFile)) ?? [];
            File.Delete(_markerFile);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _service.Log.Warn(null, "Planned actions of the last run could not be read", ex);
        }

        if (expired.Count == 0)
        {
            return;
        }

        _service.Log.Info(null, $"{expired.Count} planned action(s) expired when ue Bar was closed");
        var list = string.Join(", ", expired.Take(5).Select(e => $"{e.Title} ({e.Due.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)})"));
        _service.Notify?.Invoke(new UeNotification(CoreText.T["Agent_Scheduled_Title"], CoreText.T.Format("Agent_Scheduled_Expired", expired.Count, list), "U+E823"));
    }

    private async Task OnFinishedAsync(BusEvent e)
    {
        if (e.Payload?["id"] is not JsonValue v || !v.TryGetValue<string>(out var id))
        {
            return;
        }

        Planned? planned;
        lock (_lock)
        {
            if (_pending.Remove(id, out planned) is false)
            {
                return;
            }
        }

        WriteMarker();
        var late = e.Payload?["at"] is JsonValue at && at.TryGetValue<DateTimeOffset>(out var end) ? e.Timestamp - end : TimeSpan.Zero;
        var consumerName = _service.ConsumerName(planned.Consumer);
        if (late > LateLimit)
        {
            _service.Log.Info(planned.Consumer, $"Tool {planned.ActionId}: planned action not run – {Math.Round(late.TotalMinutes)} min late (standby)");
            Report(planned, false, CoreText.T.Format("Agent_Scheduled_TooLate", planned.Title, consumerName));
            return;
        }

        var action = _service.Bus.GetDescribedActions().FirstOrDefault(a => a.ActionId == planned.ActionId);
        if (action is null || AgentToolService.IsForbidden(planned.ActionId) || !_service.IsEnabled(planned.Consumer) || _service.GetPolicy(planned.Consumer, action) == AgentToolPolicy.Off)
        {
            _service.Log.Info(planned.Consumer, $"Tool {planned.ActionId}: planned action not run (switched off meanwhile)");
            Report(planned, false, CoreText.T.Format("Agent_Scheduled_Off", planned.Title, consumerName));
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await _service.Bus.InvokeAsHostAsync(planned.Consumer, planned.ActionId, planned.Arguments, AgentToolService.CallTimeout, CancellationToken.None).ConfigureAwait(false);
        _service.Log.Info(planned.Consumer, $"Tool {planned.ActionId} (planned): {(result.Success ? "done" : $"failed ({result.Error})")} in {clock.ElapsedMilliseconds} ms");
        Report(planned, result.Success, result.Success
            ? CoreText.T.Format("Agent_Scheduled_Done", planned.Title, consumerName)
            : CoreText.T.Format("Agent_Scheduled_Failed", planned.Title, consumerName, Clip(result.Message ?? "")));
    }

    private void OnRemoved(BusEvent e)
    {
        if (e.Payload?["id"] is not JsonValue v || !v.TryGetValue<string>(out var id))
        {
            return;
        }

        Planned? planned;
        lock (_lock)
        {
            _pending.Remove(id, out planned);
        }

        if (planned is not null)
        {
            WriteMarker();
            _service.Log.Info(planned.Consumer, $"Tool {planned.ActionId}: planned action cancelled by the user");
        }
    }

    private void Report(Planned planned, bool success, string message)
    {
        _service.Notify?.Invoke(new UeNotification(_service.ConsumerName(planned.Consumer), message, success ? "U+E73E" : "U+E7BA", TimeSpan.FromSeconds(15)));
        Ran?.Invoke(this, (planned, success));
    }

    private void WriteMarker()
    {
        if (_markerFile is null)
        {
            return;
        }

        try
        {
            var entries = Pending.Select(p => new MarkerEntry(p.Title, p.Due)).ToList();
            if (entries.Count == 0)
            {
                File.Delete(_markerFile);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_markerFile)!);
            File.WriteAllText(_markerFile, JsonSerializer.Serialize(entries));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _service.Log.Warn(null, "The list of planned actions could not be written", ex);
        }
    }

    private static string Clip(string text) => text.Length > 120 ? text[..120] + "…" : text;

    public void Dispose()
    {
        foreach (var sub in _subscriptions)
        {
            sub.Dispose();
        }

        _subscriptions.Clear();
    }

    private sealed record MarkerEntry(string Title, DateTimeOffset Due);
}
