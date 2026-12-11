// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Text.Json.Nodes;
using UeBar.Sdk;

namespace UeBar.Modules.HomeAssistant.Tests;

/// <summary>
/// P3-4: Home Assistant as tools – only entities exposed to Assist are visible and controllable, only the usual services
/// of a domain, no free service call, understandable errors.
/// </summary>
public sealed class HaToolsTests
{
    [Fact]
    public async Task Devices_lists_only_exposed_entities()
    {
        await using var server = Server();
        await using var run = await ConnectAsync(server);
        var bus = Register(run);

        var result = await bus.CallAsync(HaTools.DevicesAction, null);

        var ids = result!["devices"]!.AsArray().Select(d => d!["entity_id"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["light.example_room", "lock.front_door", "switch.example_fan"], ids); // not the hidden light
        var light = result["devices"]!.AsArray().Single(d => d!["entity_id"]!.GetValue<string>() == "light.example_room")!;
        Assert.Equal(("on", 50.0), (light["state"]!.GetValue<string>(), light["brightness_percent"]!.GetValue<double>()));

        var filtered = await bus.CallAsync(HaTools.DevicesAction, new JsonObject { ["query"] = "fan" });
        Assert.Single(filtered!["devices"]!.AsArray());
    }

    [Fact]
    public async Task Control_runs_the_usual_service_only_for_exposed_devices()
    {
        await using var server = Server();
        await using var run = await ConnectAsync(server);
        var bus = Register(run);

        await bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "light.example_room", ["action"] = "turn_on" });
        var call = Assert.Single(server.ReceivedOfType("call_service"));
        Assert.Equal(("light", "turn_on", "light.example_room"), (call["domain"]!.ToString(), call["service"]!.ToString(), call["target"]!["entity_id"]!.ToString()));

        await bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "light.example_room", ["action"] = "set_brightness", ["value"] = 30 });
        var brightness = server.ReceivedOfType("call_service").Last();
        Assert.Equal(30, brightness["service_data"]!["brightness_pct"]!.GetValue<double>());

        // not exposed, unknown, a domain that is not allowed: nothing is called, the reason is understandable
        var hidden = await Assert.ThrowsAsync<ArgumentException>(() => bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "light.hidden", ["action"] = "turn_on" }));
        Assert.Contains("not found", hidden.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ArgumentException>(() => bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "light.gibt_es_nicht", ["action"] = "turn_on" }));
        await Assert.ThrowsAsync<ArgumentException>(() => bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "lock.front_door", ["action"] = "turn_on" }));
        await Assert.ThrowsAsync<ArgumentException>(() => bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "switch.example_fan", ["action"] = "set_temperature", ["value"] = 20 }));
        Assert.Equal(2, server.ReceivedOfType("call_service").Count());
    }

    [Fact]
    public void Only_fixed_services_no_free_service_call()
    {
        Assert.Equal(("turn_on", (JsonObject?)null), HaTools.ServiceFor("scene", "activate", null, null));
        Assert.Equal("media_next_track", HaTools.ServiceFor("media_player", "media_next", null, null).Service);
        Assert.Equal(0.4, HaTools.ServiceFor("media_player", "set_volume", 40, null).Data!["volume_level"]!.GetValue<double>(), 3);
        Assert.Throws<ArgumentException>(() => HaTools.ServiceFor("script", "turn_off", null, null));
        Assert.DoesNotContain("notify", HaTools.ControlDomains);
        Assert.DoesNotContain("lock", HaTools.ControlDomains);
    }

    [Fact]
    public async Task Undo_of_turn_on_is_turn_off()
    {
        await using var server = Server();
        await using var run = await ConnectAsync(server);
        var bus = Register(run);
        var undo = bus.Descriptions[HaTools.ControlAction].UndoOf!(new JsonObject { ["entity_id"] = "light.example_room", ["action"] = "turn_on" }, null);
        Assert.Equal(HaTools.ControlAction, undo!.ActionId);
        Assert.Equal("turn_off", undo.Arguments!["action"]!.GetValue<string>());
        Assert.Null(bus.Descriptions[HaTools.ControlAction].UndoOf!(new JsonObject { ["entity_id"] = "scene.x", ["action"] = "activate" }, null));
        Assert.Equal(AgentToolKind.Control, bus.Descriptions[HaTools.ControlAction].Kind);
        Assert.Equal(AgentToolKind.Read, bus.Descriptions[HaTools.DevicesAction].Kind);
    }

    [Fact]
    public async Task A_token_of_no_administrator_gets_an_understandable_error()
    {
        await using var server = Server();
        server.IsAdmin = false;
        await using var run = await ConnectAsync(server);
        var bus = Register(run);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bus.CallAsync(HaTools.DevicesAction, null));
        Assert.Contains("administrator", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_admin_token_the_assistant_sees_and_controls_the_devices_on_the_tiles()
    {
        // P3-5 (planning): Home Assistant does not tell a non-admin what is exposed to Assist – the devices on the user's
        // tiles take its place, and the settings page "Tools" says so.
        await using var server = Server();
        server.IsAdmin = false;
        await using var run = await ConnectAsync(server);
        var bus = new CapturingBus();
        var tiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "light.hidden", "switch.example_fan" };
        var tools = new HaTools(run.Client, TimeProvider.System, () => tiles);
        tools.Register(bus);

        var result = await bus.CallAsync(HaTools.DevicesAction, null);

        var ids = result!["devices"]!.AsArray().Select(d => d!["entity_id"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["light.hidden", "switch.example_fan"], ids); // the tiles, not the Assist list
        Assert.Contains("tiles", result["note"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(tools.UsesTileFallback);

        await bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "light.hidden", ["action"] = "turn_on" });
        Assert.Single(server.ReceivedOfType("call_service"));
        var notOnTile = await Assert.ThrowsAsync<ArgumentException>(() => bus.CallAsync(HaTools.ControlAction, new JsonObject { ["entity_id"] = "light.example_room", ["action"] = "turn_on" }));
        Assert.Contains("tiles", notOnTile.Message, StringComparison.Ordinal);
        Assert.Single(server.ReceivedOfType("call_service"));
    }

    [Fact]
    public async Task The_module_explains_the_tile_fallback_on_the_tools_page()
    {
        await using var env = new HaTileTests.TileEnv();
        await env.StartAsync();
        Assert.Null(env.Module.AgentToolNote); // admin: the Assist list

        env.Server.IsAdmin = false;
        await env.Registry.RestartModuleAsync(HomeAssistantModule.ModuleId);
        Assert.True(await Wait.UntilAsync(() => env.Module.Client.IsAdmin == false));
        Assert.Contains("Kachel", env.Module.AgentToolNote ?? "", StringComparison.Ordinal);
    }

    private static FakeHaServer Server()
    {
        var server = new FakeHaServer();
        server.AddState("light.example_room", "on", "Zimmer", new JsonObject { ["brightness"] = 127.5 });
        server.AddState("switch.example_fan", "off", "Ventilator");
        server.AddState("light.hidden", "off", "Versteckt");
        server.AddState("lock.front_door", "locked", "Tür");
        server.Exposed["light.example_room"] = true;
        server.Exposed["switch.example_fan"] = true;
        server.Exposed["light.hidden"] = false;
        server.Exposed["lock.front_door"] = true;
        return server;
    }

    private static async Task<RunningClient> ConnectAsync(FakeHaServer server)
    {
        var run = new RunningClient(new HaSettings(server.BaseUrl, null, server.ValidToken, true));
        Assert.True(await run.WaitForAsync(HaConnectionState.ConnectedLocal));
        return run;
    }

    private static CapturingBus Register(RunningClient run)
    {
        var bus = new CapturingBus();
        new HaTools(run.Client, TimeProvider.System).Register(bus);
        return bus;
    }

    /// <summary>Takes the described actions a plugin publishes and calls them directly.</summary>
    private sealed class CapturingBus : IModuleBus, IDescribedBus
    {
        private readonly Dictionary<string, BusActionHandler> _handlers = new(StringComparer.Ordinal);

        public Dictionary<string, BusActionDescription> Descriptions { get; } = new(StringComparer.Ordinal);

        public string ModuleId => "homeassistant";

        public Task<JsonNode?> CallAsync(string id, JsonNode? arguments) => _handlers[id](new BusCall("test", id, arguments), CancellationToken.None);

        public BusResult PublishAction(string actionId, BusActionHandler handler, BusActionDescription description)
        {
            _handlers[actionId] = handler;
            Descriptions[actionId] = description;
            return BusResult.Ok();
        }

        public BusResult PublishAction(string actionId, BusActionHandler handler, string? description = null)
        {
            _handlers[actionId] = handler;
            return BusResult.Ok();
        }

        public BusResult PublishEvent(string eventId, string? description = null) => BusResult.Ok();

        public BusResult RaiseEvent(string eventId, JsonNode? payload = null) => BusResult.Ok();

        public BusResult PublishValue(string valueId, JsonNode? initialValue = null, string? description = null) => BusResult.Ok();

        public BusResult SetValue(string valueId, JsonNode? value) => BusResult.Ok();

        public Task<BusResult> InvokeAsync(string actionId, JsonNode? arguments = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(BusResult.Fail(BusErrorKind.NotFound, "no"));

        public BusSubscription SubscribeEvent(string eventId, Action<BusEvent> handler) => new(BusResult.Ok(), null);

        public BusResult GetValue(string valueId) => BusResult.Fail(BusErrorKind.NotFound, "no");

        public BusSubscription SubscribeValue(string valueId, Action<BusValueChanged> handler) => new(BusResult.Ok(), null);

        public IReadOnlyList<BusPublication> GetVisiblePublications() => [];

        public void RequestPermission(string providerModuleId, BusAccess access, string? reason = null)
        {
        }
    }
}
