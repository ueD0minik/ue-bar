// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Text.Json.Nodes;
using UeBar.Core.Bus;
using UeBar.Core.Localization;
using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.Core.Pins;

/// <summary>
/// The ways into the pins besides the SDK (P2-5): the quick command <c>pin &lt;text&gt;</c> (quick search and
/// Assist) and the bus action <c>pins.create_text</c> – with a permission like every action (owner
/// <see cref="PinManager.HostId"/>).
/// </summary>
public static class PinCommands
{
    public const string Prefix = "pin";

    public const string CreateTextAction = "pins.create_text";

    public static void Register(PinManager pins, QuickCommandService quickCommands, ModuleBus bus)
    {
        quickCommands.AddHostCommand(
            PinManager.HostId,
            new QuickCommandInfo(Prefix, CoreText.T["Pin_QuickCommand"], "Pin"),
            text => Task.FromResult(CreateFromCommand(pins, text)));

        var host = bus.For(PinManager.HostId);
        var published = host.PublishDescribedAction(
            CreateTextAction,
            (call, _) => Task.FromResult(CreateFromBus(pins, call)),
            new BusActionDescription("Pin a text note on the screen (a small window that stays on top). Returns its id.", AgentToolKind.Control)
            {
                Label = CoreText.T.Get("ToolLabel_PinAText", System.Globalization.CultureInfo.InvariantCulture),
                LabelDe = CoreText.T.Get("ToolLabel_PinAText", System.Globalization.CultureInfo.GetCultureInfo("de")),
                Parameters =
                [
                    new("text", AgentParameterType.String, "The text of the pin") { Required = true, MaxLength = PinManager.MaxTextLength },
                    new("title", AgentParameterType.String, "Optional short title") { MaxLength = 80 },
                ],
                DescribeCall = args => CoreText.T.Format("Tool_PinCreate", Short(Str(args?["text"]))),
                UndoOf = (_, result) => Str(result?["id"]) is { Length: > 0 } id ? new BusUndo(CloseAction, new JsonObject { ["id"] = id }) : null,
            });
        if (!published.Success)
        {
            throw new InvalidOperationException(published.Message ?? "pins.create_text not published");
        }

        PinTools.Register(pins, host);
        PinTools.RegisterImagePin(pins, host);
    }

    internal static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    internal static string Short(string? text)
    {
        var line = (text ?? "").ReplaceLineEndings(" ").Trim();
        return line.Length > 40 ? line[..40] + "…" : line;
    }

    public const string ListAction = "pins.list";
    public const string ReadAction = "pins.read";
    public const string UpdateAction = "pins.update";
    public const string CloseAction = "pins.close";

    /// <summary>P3-5: pins an image of the assistant's conversation (by its image ID).</summary>
    public const string CreateImageAction = "pins.create_image";

    /// <summary>"pin Buy milk" → a text pin of the user.</summary>
    public static QuickCommandResult CreateFromCommand(PinManager pins, string text) =>
        pins.CreateText(text) is not null
            ? new QuickCommandResult(true, CoreText.T["Pin_Created"])
            : new QuickCommandResult(false, string.IsNullOrWhiteSpace(text) ? CoreText.T["Pin_NoText"] : CoreText.T.Format("Pin_TooMany", PinManager.MaxPins));

    /// <summary>
    /// <c>{ "text": "…", "title": "…" }</c> → <c>{ "id": "…" }</c>. The pin belongs to the calling plugin, so it
    /// can see and close it through its <see cref="IPinService"/>.
    /// </summary>
    public static JsonNode? CreateFromBus(PinManager pins, BusCall call)
    {
        var text = call.Arguments?["text"]?.GetValue<string>();
        var title = call.Arguments?["title"] is JsonValue t && t.TryGetValue<string>(out var s) ? s : null;
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("pins.create_text needs { \"text\": \"…\" }");
        }

        var id = pins.CreateText(text, title, owner: call.CallerModuleId)
            ?? throw new InvalidOperationException($"At most {PinManager.MaxPins} pins");
        return new JsonObject { ["id"] = id };
    }
}
