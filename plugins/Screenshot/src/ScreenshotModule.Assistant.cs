// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using UeBar.Sdk;
using static UeBar.Modules.Screenshot.ShotText;

namespace UeBar.Modules.Screenshot;

/// <summary>
/// P3-5: screenshots taken by an assistant without the user clicking (a monitor, the active window, a window by its
/// title, a rectangle) and what it can do with an image of its conversation: copy, save, read the text. Pinning is the
/// core's (pins.create_image). ue Bar's own windows are never on the picture (the core leaves them out).
/// </summary>
public sealed partial class ScreenshotModule
{
    public const string AssistantCaptureAction = "screenshot.take";
    public const string AssistantCopyAction = "screenshot.copy_image";
    public const string AssistantSaveAction = "screenshot.save_image";
    public const string AssistantOcrAction = "screenshot.ocr_image";

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de");

    private void PublishAssistantTools(IModuleBus bus)
    {
        bus.PublishDescribedAction(AssistantCaptureAction, async (call, ct) => await CaptureNowAsync(call, ct).ConfigureAwait(false), new BusActionDescription(
            "Take a screenshot right away, without the user clicking: mode monitor (default: the one with the mouse, or monitor = 1, 2 …), "
            + "active_window (the window the user works in), window (by part of its title) or region (x, y, width, height in pixels). "
            + "You get the image and an image_id.", AgentToolKind.Read)
        {
            Label = T.Get("ToolLabel_CaptureNow", CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_CaptureNow", German),
            AskByDefault = true,
            ReturnsContent = true,
            ReturnsImage = true,
            Parameters =
            [
                new("mode", AgentParameterType.String, "monitor (default), active_window, window or region") { AllowedValues = ["monitor", "active_window", "window", "region"] },
                new("monitor", AgentParameterType.Integer, "Monitor number from the left (mode monitor)") { Minimum = 1, Maximum = 16 },
                new("title", AgentParameterType.String, "Part of the window title (mode window)") { MaxLength = 120 },
                new("x", AgentParameterType.Integer, "Left edge in pixels (mode region)") { Minimum = -100000, Maximum = 100000 },
                new("y", AgentParameterType.Integer, "Top edge in pixels (mode region)") { Minimum = -100000, Maximum = 100000 },
                new("width", AgentParameterType.Integer, "Width in pixels (mode region)") { Minimum = 1, Maximum = 20000 },
                new("height", AgentParameterType.Integer, "Height in pixels (mode region)") { Minimum = 1, Maximum = 20000 },
            ],
            DescribeCall = args => (Text(args?["mode"]) ?? "monitor") switch
            {
                "active_window" => T["Tool_CaptureActiveWindow"],
                "window" => T.Format("Tool_CaptureWindow", Text(args?["title"]) ?? "?"),
                "region" => T["Tool_CaptureRegion"],
                _ => args?["monitor"] is JsonValue n ? T.Format("Tool_CaptureMonitorNumber", n.ToJsonString()) : T["Tool_CaptureMonitor"],
            },
        });

        bus.PublishDescribedAction(AssistantCopyAction, async (call, ct) =>
        {
            var png = ImageOf(call);
            var copied = _context is IClipboardAccess clipboard && await clipboard.SetImageAsync(png, ct).ConfigureAwait(false);
            return copied ? new JsonObject { ["copied"] = true } : throw new InvalidOperationException("The image could not be copied");
        }, new BusActionDescription("Copy an image of this conversation to the clipboard.", AgentToolKind.Control)
        {
            Label = T.Get("ToolLabel_CopyImage", CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_CopyImage", German),
            Parameters = [new("image", AgentParameterType.Image, "The image") { Required = true }],
            DescribeCall = args => T.Format("Tool_CopyImage", Text(args?["image"]) ?? "?"),
        });

        bus.PublishDescribedAction(AssistantSaveAction, (call, _) =>
        {
            var png = ImageOf(call);
            var (path, error) = ShotFiles.Save(Options.Folder, png, _time.GetLocalNow());
            if (path is null)
            {
                throw new InvalidOperationException(error ?? "The image could not be saved");
            }

            _context?.Log.Info("Screenshot of the assistant saved");
            return Task.FromResult<JsonNode?>(new JsonObject { ["saved"] = true, ["file"] = Path.GetFileName(path), ["folder"] = "the screenshot folder of the user" });
        }, new BusActionDescription("Save an image of this conversation as PNG in the user's screenshot folder (only when the user asks to save).", AgentToolKind.Control)
        {
            Label = T.Get("ToolLabel_SaveImage", CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_SaveImage", German),
            Parameters = [new("image", AgentParameterType.Image, "The image") { Required = true }],
            DescribeCall = args => T.Format("Tool_SaveImage", Text(args?["image"]) ?? "?"),
        });

        bus.PublishDescribedAction(AssistantOcrAction, async (call, ct) =>
        {
            var png = ImageOf(call);
            var outcome = await _ocr.RecognizeAsync(png, Options.OcrLanguage, ct).ConfigureAwait(false);
            return outcome.Problem switch
            {
                OcrProblem.NoLanguage => throw new InvalidOperationException("Windows has no text recognition language installed"),
                OcrProblem.Failed => throw new InvalidOperationException("The text recognition failed"),
                _ => new JsonObject { ["text"] = outcome.HasText ? outcome.Formatted(Options.OcrFormat).Trim() : "", ["language"] = outcome.Language },
            };
        }, new BusActionDescription("Read the text in an image of this conversation with the Windows text recognition (offline).", AgentToolKind.Read)
        {
            Label = T.Get("ToolLabel_OcrImage", CultureInfo.InvariantCulture),
            LabelDe = T.Get("ToolLabel_OcrImage", German),
            ReturnsContent = true,
            Parameters = [new("image", AgentParameterType.Image, "The image") { Required = true }],
            DescribeCall = args => T.Format("Tool_OcrImage", Text(args?["image"]) ?? "?"),
        });
    }

    private async Task<JsonNode?> CaptureNowAsync(BusCall call, CancellationToken cancellationToken)
    {
        if (_context is not IScreenCapture capture)
        {
            throw new InvalidOperationException("Screenshots without picking need ue Bar 1.12.0 or newer");
        }

        var args = call.Arguments;
        var request = (Text(args?["mode"]) ?? "monitor") switch
        {
            "active_window" => new ScreenCaptureRequest(ScreenCaptureMode.ActiveWindow),
            "window" => new ScreenCaptureRequest(ScreenCaptureMode.Window) { WindowTitle = Text(args?["title"]) ?? throw new ArgumentException("Mode window needs \"title\"") },
            "region" => new ScreenCaptureRequest(ScreenCaptureMode.Region)
            {
                Region = Int(args?["width"]) is { } w && Int(args?["height"]) is { } h
                    ? new ScreenRect(Int(args?["x"]) ?? 0, Int(args?["y"]) ?? 0, w, h)
                    : throw new ArgumentException("Mode region needs \"width\" and \"height\" (and x, y)"),
            },
            _ => new ScreenCaptureRequest(ScreenCaptureMode.Monitor) { MonitorNumber = Int(args?["monitor"]) },
        };
        var result = await capture.CaptureScreenAsync(request, cancellationToken).ConfigureAwait(false);
        _context?.Log.Info($"Screenshot for the assistant without picking: {result.Bounds.Width}×{result.Bounds.Height} ({request.Mode})");
        var answer = new JsonObject
        {
            ["width"] = result.Bounds.Width,
            ["height"] = result.Bounds.Height,
            ["window"] = result.WindowTitle,
            ["monitors"] = result.Monitors.Count,
        };
        if (result.Image.Length <= MaxAssistantImageBytes)
        {
            answer["imagePng"] = Convert.ToBase64String(result.Image);
        }
        else
        {
            answer["note"] = "The picture is too large to attach; take a smaller region or a single window.";
        }

        return answer;
    }

    /// <summary>The PNG the core put in place of the image ID.</summary>
    private static byte[] ImageOf(BusCall call)
    {
        try
        {
            return Convert.FromBase64String(Text(call.Arguments?["image"]) ?? throw new ArgumentException("\"image\" is missing"));
        }
        catch (FormatException)
        {
            throw new ArgumentException("The image could not be read");
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static int? Int(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? (int)Math.Round(d)
            : null;
}
