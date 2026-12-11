// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Globalization;
using System.Text.Json.Nodes;
using UeBar.Sdk;

namespace UeBar.Modules.HomeAssistant;

/// <summary>
/// P3-4: Home Assistant as tools for an assistant. It sees only the entities that are exposed to Assist in Home
/// Assistant ("Exposed to Assist" – the list the user keeps there anyway, no second list in ue Bar) and controls them
/// only through a fixed set of usual services per domain – never a free service call (that could send notifications or
/// change anything). Errors come back understandable ("not found", "not reachable").
/// </summary>
internal sealed class HaTools(HaClient client, TimeProvider time, Func<IReadOnlySet<string>>? tileEntities = null)
{
    public const string DevicesAction = "ha.devices";
    public const string ControlAction = "ha.control";

    /// <summary>Domains the assistant may control (light, switch, scene, script, climate, media – and switch-like helpers).</summary>
    public static readonly IReadOnlySet<string> ControlDomains = new HashSet<string>(StringComparer.Ordinal)
    {
        "light", "switch", "input_boolean", "fan", "scene", "script", "climate", "media_player",
    };

    /// <summary>Actions the assistant may ask for; each maps to one usual service of a domain.</summary>
    public static readonly IReadOnlyList<string> Actions =
    [
        "turn_on", "turn_off", "toggle", "set_brightness", "set_temperature", "set_hvac_mode",
        "media_play_pause", "media_next", "media_previous", "set_volume", "activate",
    ];

    private static readonly TimeSpan ExposedCacheTime = TimeSpan.FromSeconds(60);

    private readonly Lock _lock = new();
    private (DateTimeOffset At, HashSet<string> Ids)? _exposed;
    private DateTimeOffset? _notAdminAt;

    /// <summary>
    /// P3-5: the token is no administrator – Home Assistant does not say what is exposed to Assist; the assistant then sees
    /// the devices on the user's own tiles instead (the settings page "Tools" says so).
    /// </summary>
    public bool UsesTileFallback
    {
        get
        {
            lock (_lock)
            {
                return _notAdminAt is not null;
            }
        }
    }

    public void Register(IModuleBus bus)
    {
        bus.PublishDescribedAction(DevicesAction, async (call, ct) => await DevicesAsync(call, ct).ConfigureAwait(false), new BusActionDescription(
            "Home Assistant devices exposed to Assist, with area and state. Optional filter by name or area.", AgentToolKind.Read)
        {
            Label = HaText.T.Get("ToolLabel_HomeAssistantReadDevices", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = HaText.T.Get("ToolLabel_HomeAssistantReadDevices", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters = [new("query", AgentParameterType.String, "Optional part of a name or an area") { MaxLength = 60 }],
            DescribeCall = _ => HaText.T["Tool_Devices"],
        });

        bus.PublishDescribedAction(ControlAction, async (call, ct) => await ControlAsync(call, ct).ConfigureAwait(false), new BusActionDescription(
            "Control a Home Assistant device exposed to Assist (light, switch, fan, scene, script, climate, media player).", AgentToolKind.Control)
        {
            Label = HaText.T.Get("ToolLabel_HomeAssistantControlDevices", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = HaText.T.Get("ToolLabel_HomeAssistantControlDevices", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters =
            [
                new("entity_id", AgentParameterType.String, "Entity id from ha_devices") { Required = true, MaxLength = 120 },
                new("action", AgentParameterType.String, "What to do") { Required = true, AllowedValues = Actions },
                new("value", AgentParameterType.Number, "Brightness or volume in percent, or the temperature") { Minimum = -50, Maximum = 100 },
                new("hvac_mode", AgentParameterType.String, "For set_hvac_mode") { AllowedValues = ["off", "heat", "cool", "heat_cool", "auto", "dry", "fan_only"] },
            ],
            DescribeCall = Describe,
            UndoOf = (args, _) => Str(args?["action"]) switch
            {
                "turn_on" => Undo(args, "turn_off"),
                "turn_off" => Undo(args, "turn_on"),
                "toggle" or "media_play_pause" => Undo(args, Str(args?["action"])!),
                _ => null,
            },
        });
    }

    private static BusUndo Undo(JsonNode? args, string action) =>
        new(ControlAction, new JsonObject { ["entity_id"] = Str(args?["entity_id"]), ["action"] = action });

    /// <summary>"Turn on the light 'Room'" in the UI language.</summary>
    internal string Describe(JsonNode? args)
    {
        var entity = Str(args?["entity_id"]) ?? "?";
        var name = client.Index.Get(entity)?.Name is { Length: > 0 } n ? n : entity;
        var value = Number(args?["value"]) is { } number ? number.ToString("0.#", HaText.T.Culture) : "";
        return Str(args?["action"]) switch
        {
            "turn_on" => HaText.T.Format("Tool_TurnOn", name),
            "turn_off" => HaText.T.Format("Tool_TurnOff", name),
            "toggle" => HaText.T.Format("Tool_Toggle", name),
            "set_brightness" => HaText.T.Format("Tool_Brightness", name, value),
            "set_temperature" => HaText.T.Format("Tool_Temperature", name, value),
            "set_hvac_mode" => HaText.T.Format("Tool_HvacMode", name, Str(args?["hvac_mode"]) ?? "?"),
            "set_volume" => HaText.T.Format("Tool_Volume", name, value),
            "activate" => HaText.T.Format("Tool_Activate", name),
            _ => HaText.T.Format("Tool_Media", name),
        };
    }

    // ------------------------------------------------------------------ reading

    private async Task<JsonNode?> DevicesAsync(BusCall call, CancellationToken ct)
    {
        var exposed = await ExposedAsync(ct).ConfigureAwait(false);
        var states = await client.SendCommandAsync(new JsonObject { ["type"] = "get_states" }, ct).ConfigureAwait(false);
        if (!states.Success)
        {
            throw new InvalidOperationException(Reason(states));
        }

        var query = Str(call.Arguments?["query"])?.Trim();
        var list = new JsonArray();
        foreach (var state in (states.Result as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Str(state["entity_id"]) is not { } id || !exposed.Contains(id))
            {
                continue;
            }

            var entry = client.Index.Get(id);
            var attributes = state["attributes"] as JsonObject;
            var name = entry?.Name is { Length: > 0 } n ? n : Str(attributes?["friendly_name"]) ?? id;
            var area = entry?.Area;
            if (!string.IsNullOrEmpty(query)
                && !name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !(area ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
                && !id.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var item = new JsonObject { ["entity_id"] = id, ["name"] = name, ["area"] = area, ["state"] = Str(state["state"]) };
            foreach (var key in new[] { "unit_of_measurement", "current_temperature", "temperature", "hvac_mode", "media_title", "media_artist" })
            {
                if (attributes?[key] is JsonValue a)
                {
                    item[key] = a.DeepClone();
                }
            }

            if (Number(attributes?["brightness"]) is { } brightness)
            {
                item["brightness_percent"] = Math.Round(brightness / 255 * 100);
            }

            if (Number(attributes?["volume_level"]) is { } volume)
            {
                item["volume_percent"] = Math.Round(volume * 100);
            }

            list.Add(item);
            if (list.Count >= 150)
            {
                break;
            }
        }

        var note = UsesTileFallback
            ? "Home Assistant's token is no administrator, so only the devices on the user's ue Bar tiles are visible (not the Assist list)."
            : list.Count == 0 ? "No exposed device matches. Only devices exposed to Assist in Home Assistant are visible." : null;
        return new JsonObject { ["devices"] = list, ["note"] = note };
    }

    private HashSet<string> TileEntities() => new(tileEntities?.Invoke() ?? new HashSet<string>(), StringComparer.Ordinal);

    /// <summary>The entities exposed to Assist ("conversation"), kept for a minute.</summary>
    internal async Task<HashSet<string>> ExposedAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_exposed is { } cached && time.GetUtcNow() - cached.At < ExposedCacheTime)
            {
                return cached.Ids;
            }

            // No administrator: asked again once a minute (the token may have changed), meanwhile the tiles.
            if (_notAdminAt is { } at && time.GetUtcNow() - at < ExposedCacheTime)
            {
                return TileEntities();
            }
        }

        if (!client.IsConnected)
        {
            throw new InvalidOperationException("Home Assistant is not reachable right now.");
        }

        var result = await client.SendCommandAsync(new JsonObject { ["type"] = "homeassistant/expose_entity/list" }, ct).ConfigureAwait(false);
        if (!result.Success && result.ErrorCode == "unauthorized" && tileEntities is not null)
        {
            lock (_lock)
            {
                _notAdminAt = time.GetUtcNow();
                _exposed = null;
            }

            return TileEntities();
        }

        if (!result.Success)
        {
            throw new InvalidOperationException(result.ErrorCode == "unauthorized"
                ? "Home Assistant only tells administrators which devices are exposed to Assist – the user of ue Bar's token is no administrator."
                : Reason(result));
        }

        lock (_lock)
        {
            _notAdminAt = null;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (result.Result?["exposed_entities"] is JsonObject exposed)
        {
            foreach (var (id, assistants) in exposed)
            {
                if (assistants?["conversation"] is JsonValue on && on.TryGetValue<bool>(out var yes) && yes)
                {
                    ids.Add(id);
                }
            }
        }

        lock (_lock)
        {
            _exposed = (time.GetUtcNow(), ids);
        }

        return ids;
    }

    // ------------------------------------------------------------------ control

    private async Task<JsonNode?> ControlAsync(BusCall call, CancellationToken ct)
    {
        var entity = Str(call.Arguments?["entity_id"]) ?? "";
        var action = Str(call.Arguments?["action"]) ?? "";
        var domain = entity.Split('.', 2)[0];
        if (!ControlDomains.Contains(domain))
        {
            throw new ArgumentException($"Devices of the kind '{domain}' cannot be controlled by the assistant.");
        }

        var exposed = await ExposedAsync(ct).ConfigureAwait(false);
        if (!exposed.Contains(entity))
        {
            throw new ArgumentException(UsesTileFallback
                ? "Device not found, or not on one of the user's tiles (the token is no administrator, so only tile devices can be used)."
                : "Device not found, or not exposed to Assist in Home Assistant.");
        }

        var value = Number(call.Arguments?["value"]);
        var (service, data) = ServiceFor(domain, action, value, Str(call.Arguments?["hvac_mode"]));
        var result = await client.CallServiceAsync(domain, service, data, new JsonObject { ["entity_id"] = entity }, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new InvalidOperationException(Reason(result));
        }

        return new JsonObject { ["done"] = true, ["service"] = $"{domain}.{service}" };
    }

    /// <summary>The service of a domain for an action – only these, nothing else.</summary>
    internal static (string Service, JsonObject? Data) ServiceFor(string domain, string action, double? value, string? hvacMode)
    {
        var onOff = domain is "light" or "switch" or "input_boolean" or "fan" or "climate" or "media_player";
        return (domain, action) switch
        {
            (_, "turn_on" or "turn_off" or "toggle") when onOff => (action, null),
            ("scene" or "script", "activate" or "turn_on") => ("turn_on", null),
            ("light", "set_brightness") => ("turn_on", new JsonObject { ["brightness_pct"] = Math.Clamp(Required(value, "value"), 0, 100) }),
            ("climate", "set_temperature") => ("set_temperature", new JsonObject { ["temperature"] = Required(value, "value") }),
            ("climate", "set_hvac_mode") => ("set_hvac_mode", new JsonObject { ["hvac_mode"] = hvacMode ?? throw new ArgumentException("hvac_mode is missing") }),
            ("media_player", "media_play_pause" or "media_next" or "media_previous") => (action == "media_next" ? "media_next_track" : action == "media_previous" ? "media_previous_track" : "media_play_pause", null),
            ("media_player", "set_volume") => ("volume_set", new JsonObject { ["volume_level"] = Math.Clamp(Required(value, "value"), 0, 100) / 100.0 }),
            _ => throw new ArgumentException($"'{action}' is not possible for a {domain}."),
        };
    }

    private static double Required(double? value, string name) => value ?? throw new ArgumentException($"'{name}' is missing");

    private static string Reason(HaResult result) => result.ErrorCode switch
    {
        "not_connected" => "Home Assistant is not reachable right now.",
        "not_found" => "Device not found in Home Assistant.",
        "timeout" => "Home Assistant did not answer in time.",
        _ => "Home Assistant reports an error: " + (result.ErrorMessage ?? result.ErrorCode ?? "unknown"),
    };

    /// <summary>A number of any JSON origin (parsed, or made in memory as int/double).</summary>
    internal static double? Number(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
        && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>For the logs and tests: a number in the invariant culture.</summary>
    internal static string Invariant(double value) => value.ToString(CultureInfo.InvariantCulture);
}
