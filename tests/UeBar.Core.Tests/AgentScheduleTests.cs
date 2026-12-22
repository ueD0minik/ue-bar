// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using UeBar.Core.Agent;
using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.Core.Tests;

/// <summary>
/// P3-5: the assistant waits (agent_wait), plans actions for later (agent_schedule – a timer of the Timer plugin each, one
/// question for the whole plan) and works with the images of the conversation by their IDs.
/// </summary>
public sealed class AgentScheduleTests
{
    private static readonly byte[] Png = [137, 80, 78, 71, 1];

    // ------------------------------------------------------------------ wait

    [Fact]
    public async Task Wait_runs_off_the_calling_thread_with_the_clock_and_has_a_limit()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        Task<AgentToolResult>? waiting = null;
        AgentToolResult? tooLong = null;
        var returnedAt = DateTimeOffset.MinValue;
        env.Agent.Script = async (session, _, ct) =>
        {
            tooLong = await session!.CallAsync("agent_wait", new JsonObject { ["seconds"] = AgentToolService.MaxWaitSeconds + 1 }, ct);
            waiting = session.CallAsync("agent_wait", new JsonObject { ["seconds"] = 5 }, ct);
            returnedAt = env.Time.GetUtcNow(); // the call returned at once – the caller's thread is free while it waits
            await waiting;
        };

        var sending = chat.SendAsync("Warte kurz");
        Assert.True(await Wait.UntilAsync(() => waiting is not null));
        Assert.True(tooLong!.IsError); // more than 60 s: refused by the schema
        Assert.False(waiting!.IsCompleted);
        Assert.Equal(env.Start, returnedAt);
        var step = Assert.Single(chat.ToolSteps, s => s.State == ToolStepState.Running);
        Assert.Equal("⏳ 5 s", step.Title);

        env.Time.Advance(TimeSpan.FromSeconds(4));
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);
        env.Time.Advance(TimeSpan.FromSeconds(1));
        var result = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        await sending;

        Assert.False(result.IsError);
        Assert.Equal(ToolStepState.Done, chat.ToolSteps.Last().State);
    }

    // ------------------------------------------------------------------ plan

    [Fact]
    public async Task A_plan_asks_once_runs_now_starts_a_timer_and_runs_later_without_asking()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        AgentToolResult? result = null;
        env.Agent.Script = async (session, _, ct) => result = await session!.CallAsync("agent_schedule", Plan(("dev_switch", true, 0), ("dev_switch", false, 120)), ct);

        var sending = chat.SendAsync("Mach das Licht an und in 2 Minuten wieder aus");
        var question = await StepAsync(chat, ToolStepState.Proposed);
        Assert.Contains("Licht 'Zimmer' einschalten – jetzt", question.Title, StringComparison.Ordinal);
        Assert.Contains("Licht 'Zimmer' ausschalten – in 2 min", question.Title, StringComparison.Ordinal);
        Assert.False(question.AllowAlways);
        Assert.Empty(env.Device.Switches); // nothing before the answer
        Assert.Empty(env.Timer.Started);

        Assert.True(chat.ResolveToolStep(question.Id, approve: true));
        await sending;

        Assert.False(result!.IsError, result.Text);
        Assert.Equal([true], env.Device.Switches); // the first step at once
        var timer = Assert.Single(env.Timer.Started);
        Assert.Equal(120, timer.Args["seconds"]!.GetValue<int>());
        Assert.Equal("Licht 'Zimmer' ausschalten (Agent)", timer.Args["name"]!.GetValue<string>());
        Assert.True(timer.Args["transient"]!.GetValue<bool>()); // not saved
        Assert.Equal(1, env.Tools.Scheduler.Count);
        Assert.Contains("planned", result.Text, StringComparison.Ordinal);

        // The timer runs out: the action runs without another question, the user gets a short notice.
        var ran = new TaskCompletionSource<bool>();
        env.Tools.Scheduler.Ran += (_, r) => ran.TrySetResult(r.Success);
        env.Timer.Finish(timer.Id);
        Assert.True(await ran.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([true, false], env.Device.Switches);
        Assert.Equal(0, env.Tools.Scheduler.Count);
        var notice = Assert.Single(env.Notices);
        Assert.Contains("Licht 'Zimmer' ausschalten", notice.Message, StringComparison.Ordinal);
        Assert.Contains("Agent", notice.Message, StringComparison.Ordinal);
        Assert.Equal(2, chat.ToolSteps.Count); // the plan + the step that ran now; no new question later
    }

    /// <summary>
    /// P4-1: "more than 5 minutes late: only report" counts from the end of the timer – a timer the user paused for hours
    /// ends later than planned, but not late.
    /// </summary>
    [Theory]
    [InlineData(180, 0, true)] // paused for 3 hours, then ran out: runs
    [InlineData(180, 4, true)] // … and noticed 4 minutes after its end: runs
    [InlineData(180, 6, false)] // … and noticed 6 minutes after its end (standby): only reported
    [InlineData(0, 6, false)]
    public async Task Late_counts_from_the_end_of_the_timer_with_its_pauses(int pausedMinutes, int noticedLate, bool runs)
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        env.Agent.Script = async (session, _, ct) => await session!.CallAsync("agent_schedule", Plan(("dev_switch", false, 120)), ct);
        var sending = chat.SendAsync("In 2 Minuten das Licht aus");
        chat.ResolveToolStep((await StepAsync(chat, ToolStepState.Proposed)).Id, approve: true);
        await sending;
        var timer = Assert.Single(env.Timer.Started);

        env.Time.Advance(TimeSpan.FromMinutes(2 + pausedMinutes + noticedLate));
        var ran = new TaskCompletionSource<bool>();
        env.Tools.Scheduler.Ran += (_, r) => ran.TrySetResult(r.Success);
        env.Timer.Finish(timer.Id, DateTimeOffset.Now.AddMinutes(-noticedLate));

        Assert.Equal(runs, await ran.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(runs ? [false] : [], env.Device.Switches);
        Assert.Single(env.Notices); // done or not run – the user hears about it either way
    }

    [Fact]
    public async Task Rejecting_the_plan_runs_and_plans_nothing()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        AgentToolResult? result = null;
        env.Agent.Script = async (session, _, ct) => result = await session!.CallAsync("agent_schedule", Plan(("dev_switch", true, 0), ("dev_switch", false, 60)), ct);

        var sending = chat.SendAsync("Licht an, in einer Minute aus");
        var question = await StepAsync(chat, ToolStepState.Proposed);
        chat.ResolveToolStep(question.Id, approve: false);
        await sending;

        Assert.True(result!.IsError);
        Assert.Empty(env.Device.Switches);
        Assert.Empty(env.Timer.Started);
    }

    [Fact]
    public async Task Stopping_the_timer_in_the_tile_cancels_the_action()
    {
        await using var env = await Env.StartAsync();
        env.Tools.SetPolicy("agent", AgentToolService.ScheduleAction, AgentToolPolicy.Always);
        env.Tools.SetPolicy("agent", "dev.switch", AgentToolPolicy.Always);
        var chat = env.OpenChat();
        env.Agent.Script = async (session, _, ct) => await session!.CallAsync("agent_schedule", Plan(("dev_switch", false, 300)), ct);
        await chat.SendAsync("In 5 Minuten Licht aus");

        var timer = Assert.Single(env.Timer.Started); // allowed always: no question
        Assert.Equal(1, env.Tools.Scheduler.Count);
        env.Timer.Remove(timer.Id); // "Abbrechen" on the timer tile
        Assert.True(await Wait.UntilAsync(() => env.Tools.Scheduler.Count == 0));

        env.Timer.Finish(timer.Id); // a late event changes nothing
        await Task.Delay(100);
        Assert.Empty(env.Device.Switches);
        Assert.Empty(env.Notices);
    }

    [Fact]
    public async Task At_most_10_planned_actions()
    {
        await using var env = await Env.StartAsync();
        env.Tools.SetPolicy("agent", AgentToolService.ScheduleAction, AgentToolPolicy.Always);
        env.Tools.SetPolicy("agent", "dev.switch", AgentToolPolicy.Always);
        var chat = env.OpenChat();
        var results = new List<AgentToolResult>();
        env.Agent.Script = async (session, _, ct) =>
        {
            results.Add(await session!.CallAsync("agent_schedule", Plan([.. Enumerable.Range(1, 8).Select(i => ("dev_switch", i % 2 == 0, i * 60))]), ct));
            results.Add(await session.CallAsync("agent_schedule", Plan(("dev_switch", true, 600), ("dev_switch", false, 660), ("dev_switch", true, 720)), ct));
            results.Add(await session.CallAsync("agent_schedule", Plan(("dev_switch", true, 600), ("dev_switch", false, 660)), ct));
        };
        await chat.SendAsync("Viele Aktionen");

        Assert.False(results[0].IsError);
        Assert.True(results[1].IsError); // 8 + 3 > 10
        Assert.Contains("At most 10", results[1].Text, StringComparison.Ordinal);
        Assert.False(results[2].IsError); // 8 + 2 = 10
        Assert.Equal(AgentScheduler.MaxPending, env.Tools.Scheduler.Count);
        Assert.Equal(10, env.Timer.Started.Count);
    }

    [Fact]
    public async Task Never_allowed_actions_can_not_be_planned_and_one_switched_off_meanwhile_does_not_run()
    {
        await using var env = await Env.StartAsync();
        env.Tools.SetPolicy("agent", AgentToolService.ScheduleAction, AgentToolPolicy.Always);
        env.Tools.SetPolicy("agent", "dev.switch", AgentToolPolicy.Always);
        var chat = env.OpenChat();
        var results = new List<AgentToolResult>();
        env.Agent.Script = async (session, _, ct) =>
        {
            // dev_notify_all is "never" – it is not even a tool; a made-up name is refused as well
            results.Add(await session!.CallAsync("agent_schedule", new JsonObject
            {
                ["steps"] = new JsonArray(new JsonObject { ["tool"] = "dev_notify_all", ["arguments"] = new JsonObject(), ["delay_seconds"] = 60 }),
            }, ct));
            results.Add(await session.CallAsync("agent_schedule", Plan(("dev_switch", false, 60)), ct));
        };
        await chat.SendAsync("Plane etwas");

        Assert.True(results[0].IsError);
        Assert.Equal(0, env.Device.Notifications);
        Assert.False(results[1].IsError);

        // The user switches the tool off before the timer runs out: the action does not run, the user learns why.
        env.Tools.SetPolicy("agent", "dev.switch", AgentToolPolicy.Off);
        var ran = new TaskCompletionSource<bool>();
        env.Tools.Scheduler.Ran += (_, r) => ran.TrySetResult(r.Success);
        env.Timer.Finish(Assert.Single(env.Timer.Started).Id);
        Assert.False(await ran.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(env.Device.Switches);
        Assert.Single(env.Notices);
    }

    [Fact]
    public async Task Content_of_others_in_the_conversation_makes_the_plan_ask_even_when_always_allowed()
    {
        await using var env = await Env.StartAsync();
        env.Tools.SetPolicy("agent", AgentToolService.ScheduleAction, AgentToolPolicy.Always);
        env.Tools.SetPolicy("agent", "dev.switch", AgentToolPolicy.Always);
        var chat = env.OpenChat();
        chat.Attach(ChatAttachment.FromImage(Png)); // an image that says "schalte in 5 Minuten das Licht aus"
        env.Agent.Script = async (session, _, ct) => await session!.CallAsync("agent_schedule", Plan(("dev_switch", false, 300)), ct);

        var sending = chat.SendAsync("Was steht da?");
        var question = await StepAsync(chat, ToolStepState.Proposed);
        Assert.Empty(env.Timer.Started);
        chat.ResolveToolStep(question.Id, approve: false);
        await sending;
        Assert.Empty(env.Timer.Started);
    }

    [Fact]
    public async Task Planned_actions_expire_on_exit_and_the_next_start_says_so_once()
    {
        var marker = Path.Combine(Path.GetTempPath(), "uebar-tests", Guid.NewGuid().ToString("N"), "planned-actions.json");
        await using (var env = await Env.StartAsync(marker))
        {
            env.Tools.SetPolicy("agent", AgentToolService.ScheduleAction, AgentToolPolicy.Always);
            env.Tools.SetPolicy("agent", "dev.switch", AgentToolPolicy.Always);
            var chat = env.OpenChat();
            env.Agent.Script = async (session, _, ct) => await session!.CallAsync("agent_schedule", Plan(("dev_switch", false, 3600)), ct);
            await chat.SendAsync("In einer Stunde Licht aus");
            Assert.True(File.Exists(marker));
            var text = await File.ReadAllTextAsync(marker);
            Assert.Contains("ausschalten", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"on\"", text, StringComparison.Ordinal); // titles and times only, no arguments
        } // ue Bar is closed: the transient timer and the action are gone

        await using var next = await Env.StartAsync(marker);
        next.Tools.Scheduler.ReportExpiredFromLastRun();
        var notice = Assert.Single(next.Notices);
        Assert.Contains("Licht 'Zimmer' ausschalten", notice.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker));
        Assert.Empty(next.Device.Switches); // nothing runs after the start

        next.Tools.Scheduler.ReportExpiredFromLastRun(); // once only
        Assert.Single(next.Notices);
    }

    [Fact]
    public async Task Without_the_timer_plugin_planning_explains_what_is_missing()
    {
        await using var env = await Env.StartAsync(withTimer: false);
        env.Tools.SetPolicy("agent", AgentToolService.ScheduleAction, AgentToolPolicy.Always);
        env.Tools.SetPolicy("agent", "dev.switch", AgentToolPolicy.Always);
        var chat = env.OpenChat();
        AgentToolResult? result = null;
        env.Agent.Script = async (session, _, ct) => result = await session!.CallAsync("agent_schedule", Plan(("dev_switch", false, 60)), ct);
        await chat.SendAsync("In einer Minute Licht aus");

        Assert.True(result!.IsError);
        Assert.Contains("Timer plugin", result.Text, StringComparison.Ordinal);
        Assert.Equal(0, env.Tools.Scheduler.Count);
    }

    // ------------------------------------------------------------------ image IDs

    [Fact]
    public async Task Images_get_ids_of_the_conversation_and_tools_take_them_by_id()
    {
        await using var env = await Env.StartAsync();
        env.Tools.SetPolicy("agent", "dev.pin_image", AgentToolPolicy.Always);
        var chat = env.OpenChat();
        chat.Attach(ChatAttachment.FromImage(Png)); // the user's own image
        string? instructions = null;
        AgentToolResult? shot = null;
        var pinned = new List<AgentToolResult>();
        env.Agent.Script = async (session, _, ct) =>
        {
            instructions = session!.Instructions;
            shot = await session.CallAsync("dev_shot", null, ct);            // a tool returns an image: it gets an ID
            pinned.Add(await session.CallAsync("dev_pin_image", new JsonObject { ["image"] = "img1" }, ct));
            pinned.Add(await session.CallAsync("dev_pin_image", new JsonObject { ["image"] = "img2" }, ct));
            pinned.Add(await session.CallAsync("dev_pin_image", new JsonObject { ["image"] = "img9" }, ct));
        };
        // The screenshot and the attached image are content: pinning asks every time, even when always allowed.
        await ApproveAllAsync(chat, chat.SendAsync("Mach einen Screenshot und pinn beide Bilder an"));

        Assert.Contains("img1 – attached by the user", instructions, StringComparison.Ordinal);
        Assert.Contains("\"image_id\":\"img2\"", shot!.Text, StringComparison.Ordinal);
        Assert.NotNull(chat.ToolSteps.First(s => s.Title == "Shot").Image); // a preview in the chat step
        Assert.False(pinned[0].IsError);
        Assert.False(pinned[1].IsError);
        Assert.True(pinned[2].IsError);
        Assert.Contains("img1, img2", pinned[2].Text, StringComparison.Ordinal);
        Assert.Equal([Png, DeviceModule.ShotPng], env.Device.PinnedImages); // the plugin gets the picture, not the ID

        // A new conversation knows none of them.
        chat.Clear();
        AgentToolResult? afterNew = null;
        env.Agent.Script = async (session, _, ct) => afterNew = await session!.CallAsync("dev_pin_image", new JsonObject { ["image"] = "img1" }, ct);
        await chat.SendAsync("Pinn img1 an");
        Assert.True(afterNew!.IsError);
        Assert.Contains("no image", afterNew.Text, StringComparison.Ordinal);
        Assert.Equal(2, env.Device.PinnedImages.Count);
    }

    // ------------------------------------------------------------------ helpers

    private static JsonObject Plan(params (string Tool, bool On, int Delay)[] steps) => new()
    {
        ["steps"] = new JsonArray([.. steps.Select(s => (JsonNode)new JsonObject
        {
            ["tool"] = s.Tool,
            ["arguments"] = new JsonObject { ["on"] = s.On },
            ["delay_seconds"] = s.Delay,
        })]),
    };

    private static async Task ApproveAllAsync(ContentActionSession chat, Task sending)
    {
        while (!sending.IsCompleted)
        {
            foreach (var step in chat.ToolSteps.Where(s => s.State == ToolStepState.Proposed))
            {
                chat.ResolveToolStep(step.Id, approve: true);
            }

            await Task.WhenAny(sending, Task.Delay(10));
        }

        await sending;
    }

    private static async Task<ChatToolStep> StepAsync(ContentActionSession chat, ToolStepState state)
    {
        Assert.True(await Wait.UntilAsync(() => chat.ToolSteps.Any(s => s.State == state)), $"no step {state}");
        return chat.ToolSteps.Last(s => s.State == state);
    }

    private sealed class Env : IAsyncDisposable
    {
        private readonly TestEnv _env;

        private Env(FakeTimeProvider time)
        {
            Time = time;
            _env = new TestEnv(time: null);
        }

        public DateTimeOffset Start { get; } = DateTimeOffset.Parse("2026-12-11T13:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

        public FakeTimeProvider Time { get; }

        public ContentActionService Service { get; private set; } = null!;

        public AgentToolService Tools { get; private set; } = null!;

        public FakeUi Ui { get; } = new();

        public AgentProvider Agent { get; } = new();

        public DeviceModule Device { get; } = new();

        public FakeTimerModule Timer { get; } = new();

        public List<UeNotification> Notices { get; } = [];

        public static async Task<Env> StartAsync(string? marker = null, bool withTimer = true)
        {
            var env = new Env(new FakeTimeProvider(DateTimeOffset.Parse("2026-12-11T13:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
            env.Service = new ContentActionService(env._env.Registry, env._env.Log) { Ui = env.Ui };
            env.Tools = new AgentToolService(env._env.Bus, new InMemoryAgentToolSettingsStore(), env._env.Log, env.Time, marker)
            {
                TimeZone = TimeZoneInfo.Utc,
                Notify = n =>
                {
                    lock (env.Notices)
                    {
                        env.Notices.Add(n);
                    }
                },
            };
            env.Service.AgentTools = env.Tools;
            env._env.Registry.Host.ContentActions = env.Service;
            env._env.Registry.Register(env.Agent);
            env._env.Registry.Register(env.Device);
            if (withTimer)
            {
                env._env.Registry.Register(env.Timer);
            }

            await env._env.Registry.StartAllAsync();
            return env;
        }

        public ContentActionSession OpenChat()
        {
            Assert.True(Service.Run(null, "agent", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Chat, AttachOnly = true }));
            return Ui.Shown[^1];
        }

        public async ValueTask DisposeAsync()
        {
            Tools.Scheduler.Dispose();
            await _env.DisposeAsync();
        }
    }

    private sealed class FakeUi : IHostContentActionUi
    {
        public List<ContentActionSession> Shown { get; } = [];

        public Task<ContentActionEntry?> ChooseAsync(IReadOnlyList<ContentActionEntry> actions, ContentItem content, ContentActionStart start, CancellationToken cancellationToken) =>
            Task.FromResult<ContentActionEntry?>(null);

        public void Show(ContentActionSession session) => Shown.Add(session);

        public void Activate(ContentActionSession session)
        {
        }
    }

    /// <summary>An assistant plugin: its turn runs a script with the tools the app gives.</summary>
    private sealed class AgentProvider : IModule, IContentActionProvider, IAgentToolUser
    {
        public string Id => "agent";

        public string DisplayName => "Agent";

        public string Icon => "U+E8BD";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public Func<IAgentToolSession?, IContentResponse, CancellationToken, Task>? Script { get; set; }

        public IReadOnlyList<ContentActionInfo> ContentActions =>
        [
            new("chat", "Chat", ContentKinds.None) { IsChat = true, AsksQuestion = true },
        ];

        public Task StartAsync(IModuleContext context, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task RunContentActionAsync(ContentActionRequest request, IContentResponse response, CancellationToken cancellationToken)
        {
            if (Script is { } script)
            {
                await script(response.AgentTools, response, cancellationToken);
            }

            response.Append("ok");
        }
    }

    /// <summary>A light switch with undo, a "never" action, a screenshot and an action that takes an image.</summary>
    private sealed class DeviceModule : IModule
    {
        public static readonly byte[] ShotPng = [137, 80, 78, 71, 2];

        private int _notifications;

        public string Id => "dev";

        public string DisplayName => "Device";

        public string Icon => "Puzzle";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public List<bool> Switches { get; } = [];

        public List<byte[]> PinnedImages { get; } = [];

        public int Notifications => Volatile.Read(ref _notifications);

        public Task StartAsync(IModuleContext context, CancellationToken cancellationToken)
        {
            var bus = context.Bus;
            bus.PublishDescribedAction("dev.switch", (call, _) =>
            {
                var on = call.Arguments!["on"]!.GetValue<bool>();
                lock (Switches)
                {
                    Switches.Add(on);
                }

                return Task.FromResult<JsonNode?>(new JsonObject { ["on"] = on });
            }, new BusActionDescription("Switch the light", AgentToolKind.Control)
            {
                Parameters = [new("on", AgentParameterType.Boolean, "on or off") { Required = true }],
                DescribeCall = args => args?["on"]?.GetValue<bool>() == true ? "Licht 'Zimmer' einschalten" : "Licht 'Zimmer' ausschalten",
            });

            bus.PublishDescribedAction("dev.notify_all", (_, _) =>
            {
                Interlocked.Increment(ref _notifications);
                return Task.FromResult<JsonNode?>(null);
            }, new BusActionDescription("Send a message to everyone", AgentToolKind.Control));

            bus.PublishDescribedAction("dev.shot", (_, _) => Task.FromResult<JsonNode?>(new JsonObject
            {
                ["width"] = 1,
                ["imagePng"] = Convert.ToBase64String(ShotPng),
            }), new BusActionDescription("Take a screenshot", AgentToolKind.Read)
            {
                ReturnsContent = true,
                ReturnsImage = true,
                DescribeCall = _ => "Shot",
            });

            bus.PublishDescribedAction("dev.pin_image", (call, _) =>
            {
                lock (PinnedImages)
                {
                    PinnedImages.Add(Convert.FromBase64String(call.Arguments!["image"]!.GetValue<string>()));
                }

                return Task.FromResult<JsonNode?>(new JsonObject { ["pinned"] = true });
            }, new BusActionDescription("Pin an image", AgentToolKind.Control)
            {
                Parameters = [new("image", AgentParameterType.Image, "image ID") { Required = true }],
            });
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Stands in for the Timer plugin: "timer.start" (host only: transient, quiet) and its two events.</summary>
    private sealed class FakeTimerModule : IModule
    {
        private IModuleBus? _bus;
        private int _next;

        public string Id => "timer";

        public string DisplayName => "Timer";

        public string Icon => "U+E916";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public List<(string Id, JsonObject Args)> Started { get; } = [];

        public Task StartAsync(IModuleContext context, CancellationToken cancellationToken)
        {
            _bus = context.Bus;
            _bus.PublishEvent(AgentScheduler.TimerFinishedEvent);
            _bus.PublishEvent(AgentScheduler.TimerRemovedEvent);
            _bus.PublishAction(AgentScheduler.TimerStartAction, (call, _) =>
            {
                var id = $"t{Interlocked.Increment(ref _next)}";
                lock (Started)
                {
                    Started.Add((id, (JsonObject)call.Arguments!.DeepClone()));
                }

                return Task.FromResult<JsonNode?>(new JsonObject { ["id"] = id });
            });
            return Task.CompletedTask;
        }

        public void Finish(string id) => Finish(id, DateTimeOffset.Now);

        /// <summary><paramref name="end"/>: when the timer really ran out (pauses included).</summary>
        public void Finish(string id, DateTimeOffset end) =>
            _bus!.RaiseEvent(AgentScheduler.TimerFinishedEvent, new JsonObject { ["id"] = id, ["name"] = "x", ["seconds"] = 1, ["at"] = end });

        public void Remove(string id) => _bus!.RaiseEvent(AgentScheduler.TimerRemovedEvent, new JsonObject { ["id"] = id });

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
