// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Globalization;
using System.Text.Json.Nodes;
using UeBar.Modules.Windows.Logic;
using UeBar.Modules.Windows.Platform;
using UeBar.Sdk;
using static UeBar.Modules.Windows.WinText;

namespace UeBar.Modules.Windows;

/// <summary>
/// P3-4: the Windows plugin's bus actions described as tools for an assistant (contract 1.10). Reading: the state of
/// the PC, Bluetooth devices, the current media. Control: volume, mute, media, Wi-Fi, Bluetooth, brightness. Things
/// that are read only while a tile is visible (CPU, Wi-Fi, brightness) are read here on request, once per call.
/// </summary>
public sealed partial class WindowsModule
{
    private void PublishTools(IModuleBus bus)
    {
        bus.PublishDescribedAction("win.status", async (_, ct) => await StatusAsync(ct).ConfigureAwait(false), new BusActionDescription(
            "State of this PC: battery, CPU, memory, disk, Wi-Fi, Bluetooth, volume, brightness.", AgentToolKind.Read)
        {
            Label = T.Get("ToolLabel_PcStateBatteryCpuWiFi", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_PcStateBatteryCpuWiFi", System.Globalization.CultureInfo.GetCultureInfo("de")),
            DescribeCall = _ => T["Tool_Status"],
        });

        bus.PublishDescribedAction("win.bluetooth_devices", async (_, ct) =>
        {
            await RefreshDevicesAsync(ct).ConfigureAwait(false);
            var devices = new JsonArray();
            foreach (var d in State.Bluetooth)
            {
                devices.Add(new JsonObject { ["name"] = d.Name, ["connected"] = d.IsConnected, ["battery"] = d.Battery });
            }

            foreach (var b in State.ExternalBatteries)
            {
                devices.Add(new JsonObject { ["name"] = b.Name, ["connected"] = true, ["battery"] = b.Percent });
            }

            return new JsonObject { ["devices"] = devices };
        }, new BusActionDescription("Paired Bluetooth devices with connection and battery level.", AgentToolKind.Read)
        {
            Label = T.Get("ToolLabel_BluetoothDevicesWithBattery", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_BluetoothDevicesWithBattery", System.Globalization.CultureInfo.GetCultureInfo("de")),
            DescribeCall = _ => T["Tool_Devices"],
        });

        bus.PublishDescribedAction("win.media_info", (_, _) =>
        {
            var m = State.SelectedMedia;
            JsonNode? result = m is null
                ? new JsonObject { ["playing"] = false, ["note"] = "No media session." }
                : new JsonObject { ["app"] = m.AppName, ["title"] = m.Title, ["artist"] = m.Artist, ["playing"] = m.IsPlaying };
            return Task.FromResult<JsonNode?>(result);
        }, new BusActionDescription("What is playing right now (app, title, artist).", AgentToolKind.Read)
        {
            Label = T.Get("ToolLabel_CurrentMedia", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_CurrentMedia", System.Globalization.CultureInfo.GetCultureInfo("de")),
            ReturnsContent = true, // titles come from others (videos, songs)
            DescribeCall = _ => T["Tool_Media"],
        });

        bus.PublishDescribedAction("win.media_control", async (call, ct) =>
        {
            var command = Str(call.Arguments?["command"]) switch
            {
                "next" => NowPlayingCommand.Next,
                "previous" => NowPlayingCommand.Previous,
                _ => NowPlayingCommand.PlayPause,
            };
            if (State.SelectedMedia is null)
            {
                throw new InvalidOperationException("No media session");
            }

            await ExecuteNowPlayingAsync(command, ct).ConfigureAwait(false);
            return new JsonObject { ["done"] = true };
        }, new BusActionDescription("Control the current media: play/pause, next, previous.", AgentToolKind.Control)
        {
            Label = T.Get("ToolLabel_ControlMedia", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_ControlMedia", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters = [new("command", AgentParameterType.String, "play_pause, next or previous") { Required = true, AllowedValues = ["play_pause", "next", "previous"] }],
            DescribeCall = args => T[Str(args?["command"]) switch { "next" => "Tool_MediaNext", "previous" => "Tool_MediaPrevious", _ => "Tool_MediaPlayPause" }],
            UndoOf = (args, _) => Str(args?["command"]) == "play_pause" ? new BusUndo("win.media_control", new JsonObject { ["command"] = "play_pause" }) : null,
        });

        bus.PublishDescribedAction("win.wifi", async (call, ct) => await SetRadioAsync(true, Bool(call.Arguments?["on"]), ct).ConfigureAwait(false),
            new BusActionDescription("Turn Wi-Fi on or off.", AgentToolKind.Control)
            {
                Label = T.Get("ToolLabel_TurnWiFiOnOff", System.Globalization.CultureInfo.InvariantCulture),
                LabelDe = T.Get("ToolLabel_TurnWiFiOnOff", System.Globalization.CultureInfo.GetCultureInfo("de")),
                Parameters = [new("on", AgentParameterType.Boolean, "true = on, false = off") { Required = true }],
                DescribeCall = args => T[Bool(args?["on"]) ? "Tool_WifiOn" : "Tool_WifiOff"],
                UndoOf = (args, result) => result?["changed"]?.GetValue<bool>() == true ? new BusUndo("win.wifi", new JsonObject { ["on"] = !Bool(args?["on"]) }) : null,
            });

        bus.PublishDescribedAction("win.bluetooth", async (call, ct) => await SetRadioAsync(false, Bool(call.Arguments?["on"]), ct).ConfigureAwait(false),
            new BusActionDescription("Turn Bluetooth on or off.", AgentToolKind.Control)
            {
                Label = T.Get("ToolLabel_TurnBluetoothOnOff", System.Globalization.CultureInfo.InvariantCulture),
                LabelDe = T.Get("ToolLabel_TurnBluetoothOnOff", System.Globalization.CultureInfo.GetCultureInfo("de")),
                Parameters = [new("on", AgentParameterType.Boolean, "true = on, false = off") { Required = true }],
                DescribeCall = args => T[Bool(args?["on"]) ? "Tool_BluetoothOn" : "Tool_BluetoothOff"],
                UndoOf = (args, result) => result?["changed"]?.GetValue<bool>() == true ? new BusUndo("win.bluetooth", new JsonObject { ["on"] = !Bool(args?["on"]) }) : null,
            });

        bus.PublishDescribedAction("win.brightness", (call, _) =>
        {
            var before = Platform.System.GetBrightness() ?? throw new InvalidOperationException("This PC has no built-in display whose brightness can be set");
            var percent = (int)Math.Round(Number(call.Arguments?["percent"]) ?? before);
            Platform.System.SetBrightness(Math.Clamp(percent, 0, 100));
            Signal(Area.Brightness);
            return Task.FromResult<JsonNode?>(new JsonObject { ["percent"] = Math.Clamp(percent, 0, 100), ["previous"] = before });
        }, new BusActionDescription("Set the brightness of the built-in display (laptops).", AgentToolKind.Control)
        {
            Label = T.Get("ToolLabel_SetBrightness", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_SetBrightness", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters = [new("percent", AgentParameterType.Integer, "0–100") { Required = true, Minimum = 0, Maximum = 100 }],
            DescribeCall = args => T.Format("Tool_Brightness", Percent(args?["percent"])),
            UndoOf = (_, result) => result?["previous"] is JsonValue p ? new BusUndo("win.brightness", new JsonObject { ["percent"] = p.DeepClone() }) : null,
        });

        // P3-5: "… and in 5 minutes my monitor off" – no undo: the next mouse move turns the monitors on again.
        bus.PublishDescribedAction("win.displays_off", (_, _) =>
        {
            Platform.System.TurnDisplaysOff();
            return Task.FromResult<JsonNode?>(new JsonObject { ["off"] = true, ["note"] = "The next mouse move or key press turns them on again." });
        }, new BusActionDescription("Switch the monitors off (energy saving). Moving the mouse turns them on again.", AgentToolKind.Control)
        {
            Label = T.Get("ToolLabel_DisplaysOff", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_DisplaysOff", System.Globalization.CultureInfo.GetCultureInfo("de")),
            DescribeCall = _ => T["Tool_DisplaysOff"],
        });
    }

    /// <summary>Reads what the tiles read only while visible – once, on request.</summary>
    private async Task<JsonNode?> StatusAsync(CancellationToken cancellationToken)
    {
        var platform = Platform;
        var power = platform.System.GetPower();
        var radio = platform.Radio.GetState();
        SystemSample? sample = null;
        try
        {
            sample = await platform.System.SampleAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            // no counters on this PC
        }

        int? brightness = null;
        try
        {
            brightness = platform.System.GetBrightness();
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // no WMI brightness
        }

        var audio = State.Audio;
        var result = new JsonObject
        {
            ["battery"] = power.HasBattery
                ? new JsonObject { ["percent"] = power.Percent, ["charging"] = power.IsCharging, ["pluggedIn"] = power.OnAc, ["minutesLeft"] = power.Remaining is { } r ? (int)r.TotalMinutes : null }
                : null,
            ["wifi"] = RadioText(radio.Wifi),
            ["wifiConnected"] = radio.WifiConnected,
            ["bluetooth"] = RadioText(radio.Bluetooth),
            ["volumePercent"] = (int)Math.Round(audio.Volume * 100),
            ["muted"] = audio.Muted,
            ["output"] = audio.Default?.Name,
            ["brightnessPercent"] = brightness,
        };
        if (sample is { } s)
        {
            result["cpuPercent"] = Math.Round(s.CpuPercent);
            result["memoryPercent"] = Math.Round(s.MemoryPercent);
            result["memoryUsedGb"] = Math.Round(s.MemoryUsedGb, 1);
            result["memoryTotalGb"] = Math.Round(s.MemoryTotalGb, 1);
            result["diskFreeGb"] = Math.Round(s.DiskFreeGb, 1);
        }

        return result;
    }

    private async Task<JsonNode?> SetRadioAsync(bool wifi, bool on, CancellationToken cancellationToken)
    {
        var radio = Platform.Radio;
        var state = wifi ? radio.GetState().Wifi : radio.GetState().Bluetooth;
        if (state == RadioSwitch.Unavailable)
        {
            throw new InvalidOperationException(wifi ? "This PC has no Wi-Fi" : "This PC has no Bluetooth");
        }

        if (state == RadioSwitch.Disabled)
        {
            throw new InvalidOperationException("Switched off by airplane mode or hardware – cannot be switched from here");
        }

        if (state == (on ? RadioSwitch.On : RadioSwitch.Off))
        {
            return new JsonObject { ["on"] = on, ["changed"] = false };
        }

        var ok = wifi ? await radio.SetWifiAsync(on, cancellationToken).ConfigureAwait(false) : await radio.SetBluetoothAsync(on, cancellationToken).ConfigureAwait(false);
        Signal(Area.Radio);
        return ok ? new JsonObject { ["on"] = on, ["changed"] = true } : throw new InvalidOperationException("Windows did not switch it");
    }

    private static string RadioText(RadioSwitch state) => state switch
    {
        RadioSwitch.On => "on",
        RadioSwitch.Off => "off",
        RadioSwitch.Disabled => "off (airplane mode or hardware switch)",
        _ => "not available",
    };

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Bool(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static string Percent(JsonNode? node) => (Number(node) ?? 0).ToString("0", CultureInfo.InvariantCulture) + " %";
}
