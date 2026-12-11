// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Text.Json.Nodes;
using UeBar.Core.Localization;
using UeBar.Sdk;

namespace UeBar.Core.Pins;

/// <summary>
/// P3-4: the pins as tools for an assistant – list, read (text or image), change and close. Pins are content of the
/// user: reading them marks the conversation (every control action asks from then on). Only described actions, so they
/// run through the tool catalog; on the bus they need a permission like every action.
/// </summary>
internal static class PinTools
{
    public static void Register(PinManager pins, IModuleBus bus)
    {
        bus.PublishDescribedAction(PinCommands.ListAction, (_, _) => Task.FromResult<JsonNode?>(List(pins)), new BusActionDescription(
            "List the pins on the screen: id, kind (text/image), title, visible.", AgentToolKind.Read)
        {
            Label = CoreText.T.Get("ToolLabel_ListPins", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = CoreText.T.Get("ToolLabel_ListPins", System.Globalization.CultureInfo.GetCultureInfo("de")),
            ReturnsContent = true,
            DescribeCall = _ => CoreText.T["Tool_PinList"],
        });

        bus.PublishDescribedAction(PinCommands.ReadAction, (call, _) => Task.FromResult(Read(pins, call)), new BusActionDescription(
            "Read one pin: its text, or its image.", AgentToolKind.Read)
        {
            Label = CoreText.T.Get("ToolLabel_ReadAPin", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = CoreText.T.Get("ToolLabel_ReadAPin", System.Globalization.CultureInfo.GetCultureInfo("de")),
            ReturnsContent = true,
            ReturnsImage = true,
            Parameters = [new("id", AgentParameterType.String, "Pin id from pins_list") { Required = true, MaxLength = 64 }],
            DescribeCall = args => CoreText.T.Format("Tool_PinRead", TitleOf(pins, args)),
        });

        bus.PublishDescribedAction(PinCommands.UpdateAction, (call, _) => Task.FromResult(Update(pins, call)), new BusActionDescription(
            "Change the text or the title of a pin.", AgentToolKind.Control)
        {
            Label = CoreText.T.Get("ToolLabel_ChangeAPin", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = CoreText.T.Get("ToolLabel_ChangeAPin", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters =
            [
                new("id", AgentParameterType.String, "Pin id from pins_list") { Required = true, MaxLength = 64 },
                new("text", AgentParameterType.String, "New text (text pins only)") { MaxLength = PinManager.MaxTextLength },
                new("title", AgentParameterType.String, "New title") { MaxLength = 80 },
            ],
            DescribeCall = args => CoreText.T.Format("Tool_PinUpdate", TitleOf(pins, args)),
        });

        bus.PublishDescribedAction(PinCommands.CloseAction, (call, _) => Task.FromResult(Close(pins, call)), new BusActionDescription(
            "Close (remove) a pin.", AgentToolKind.Control)
        {
            Label = CoreText.T.Get("ToolLabel_CloseAPin", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = CoreText.T.Get("ToolLabel_CloseAPin", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters = [new("id", AgentParameterType.String, "Pin id from pins_list") { Required = true, MaxLength = 64 }],
            DescribeCall = args => CoreText.T.Format("Tool_PinClose", TitleOf(pins, args)),
        });
    }

    /// <summary>P3-5: an image of the conversation (a screenshot of a tool, an attached image) as a pin.</summary>
    public static void RegisterImagePin(PinManager pins, IModuleBus bus) =>
        bus.PublishDescribedAction(PinCommands.CreateImageAction, (call, _) => Task.FromResult(CreateImage(pins, call)), new BusActionDescription(
            "Pin an image of this conversation on the screen (a screenshot or an image the user attached). Returns the pin id.", AgentToolKind.Control)
        {
            Label = CoreText.T.Get("ToolLabel_PinAnImage", System.Globalization.CultureInfo.InvariantCulture),
            LabelDe = CoreText.T.Get("ToolLabel_PinAnImage", System.Globalization.CultureInfo.GetCultureInfo("de")),
            Parameters =
            [
                new("image", AgentParameterType.Image, "The image to pin") { Required = true },
                new("title", AgentParameterType.String, "Optional short title") { MaxLength = 80 },
            ],
            DescribeCall = args => CoreText.T.Format("Tool_PinImage", PinCommands.Str(args?["image"]) ?? "?"),
            UndoOf = (_, result) => PinCommands.Str(result?["id"]) is { Length: > 0 } id ? new BusUndo(PinCommands.CloseAction, new JsonObject { ["id"] = id }) : null,
        });

    private static JsonNode? CreateImage(PinManager pins, BusCall call)
    {
        byte[] data;
        try
        {
            data = Convert.FromBase64String(PinCommands.Str(call.Arguments?["image"]) ?? "");
        }
        catch (FormatException)
        {
            throw new ArgumentException("The image could not be read");
        }

        var id = pins.CreateImage(data, PinCommands.Str(call.Arguments?["title"]), owner: PinManager.HostId)
            ?? throw new InvalidOperationException("The image could not be pinned (not an image, or too large)");
        return new JsonObject { ["id"] = id };
    }

    private static string TitleOf(PinManager pins, JsonNode? args) =>
        PinCommands.Str(args?["id"]) is { } id && pins.Find(id) is { } pin ? PinCommands.Short(pin.Title) : "?";

    private static JsonNode List(PinManager pins) => new JsonObject
    {
        ["pins"] = new JsonArray([.. pins.Pins.Select(p => (JsonNode?)new JsonObject
        {
            ["id"] = p.Id,
            ["kind"] = p.Kind == PinKind.Image ? "image" : "text",
            ["title"] = p.Title,
            ["visible"] = !p.Hidden,
        })]),
    };

    private static PinRecord Find(PinManager pins, BusCall call) =>
        PinCommands.Str(call.Arguments?["id"]) is { } id && pins.Find(id) is { } pin ? pin : throw new ArgumentException("No pin with this id");

    private static JsonNode? Read(PinManager pins, BusCall call)
    {
        var pin = Find(pins, call);
        var result = new JsonObject { ["id"] = pin.Id, ["kind"] = pin.Kind == PinKind.Image ? "image" : "text", ["title"] = pin.Title };
        if (pin.Kind == PinKind.Text)
        {
            result["text"] = pin.Text ?? "";
            return result;
        }

        if (pins.ImagePath(pin) is { } path && File.Exists(path))
        {
            var data = File.ReadAllBytes(path);
            if (ImageFormat.Detect(data) == "png" && data.Length <= 5 * 1024 * 1024)
            {
                result["imagePng"] = Convert.ToBase64String(data);
            }
            else
            {
                result["note"] = "The image is too large or not a PNG and could not be attached.";
            }
        }

        return result;
    }

    private static JsonNode? Update(PinManager pins, BusCall call)
    {
        var pin = Find(pins, call);
        var text = PinCommands.Str(call.Arguments?["text"]);
        var title = PinCommands.Str(call.Arguments?["title"]);
        if (text is null && title is null)
        {
            throw new ArgumentException("Give a new text or title");
        }

        if (text is not null && (pin.Kind != PinKind.Text || string.IsNullOrWhiteSpace(text)))
        {
            throw new ArgumentException("Only a text pin gets a text");
        }

        pins.Update(pin.Id, PinChangeKind.Content, p =>
        {
            if (text is not null)
            {
                p.Text = text;
            }

            if (title is not null)
            {
                p.Title = PinManager.TitleOf(title, p.Text ?? "");
            }
        });
        return new JsonObject { ["id"] = pin.Id, ["changed"] = true };
    }

    private static JsonNode? Close(PinManager pins, BusCall call)
    {
        var pin = Find(pins, call);
        return new JsonObject { ["closed"] = pins.Close(pin.Id) };
    }
}
