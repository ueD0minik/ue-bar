// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UeBar.App.Bar.Views;
using UeBar.App.ContentActions;
using UeBar.App.Pins;
using UeBar.Bar;
using UeBar.Core.Modules;
using UeBar.Core.Pins;
using UeBar.Sdk;

namespace UeBar.App.Tests;

/// <summary>
/// P3-3-Fix 1 without the real clipboard: Ctrl+V with what each source puts on the clipboard (built as fakes), the hint
/// "also a picture", the content of an action shown at once as an attachment, the shared chat of tab and tiles, the
/// small chat tile, and the same list of actions at every place.
/// </summary>
public sealed class ChatPasteSourceTests
{
    private static BitmapSource Picture(Color color) => ChatDesktopTests.Picture(64, 40, color);

    private static MemoryStream Png(BitmapSource picture) => new(ChatImages.Encode(picture));

    /// <summary>A CF_DIB as apps put it: a BMP file without its 14-byte file header.</summary>
    private static MemoryStream Dib(BitmapSource picture)
    {
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var bmp = new MemoryStream();
        encoder.Save(bmp);
        return new MemoryStream(bmp.ToArray()[14..]);
    }

    private static (ChatPaste Decision, int Images, string Text, bool Hint) Paste(ChatEnv env, Func<DataObject> data) => Wpf.Run(() =>
    {
        var view = new ChatView(env.Service.GetEmbedded("paste-" + Guid.NewGuid().ToString("N"), "ai", "chat")!, env.Ui, windowChrome: false);
        var decision = view.PasteFrom(data());
        return (decision, view.Session.PendingAttachments.Count(a => a.IsImage), view.Input.Text, view.PictureHintShown);
    });

    [Fact]
    public async Task Snipping_tool_dib_and_dibv5_become_a_picture()
    {
        await using var env = await ChatEnv.StartAsync();
        foreach (var format in new[] { DataFormats.Dib, DataFormats.GetDataFormat(17).Name })
        {
            var result = Paste(env, () =>
            {
                var data = new DataObject();
                data.SetData(format, Dib(Picture(Colors.Teal)), autoConvert: false);
                return data;
            });
            Assert.Equal((ChatPasteKind.Images, 1, "", false), (result.Decision.Kind, result.Images, result.Text, result.Hint));
        }
    }

    [Fact]
    public async Task Ue_bar_screenshot_and_history_entry_png_and_bitmap_become_a_picture()
    {
        await using var env = await ChatEnv.StartAsync();
        var result = Paste(env, () =>
        {
            // Like ClipboardAccess.SetImageAsync (screenshot "Copy", an entry of the Win+V history).
            var picture = Picture(Colors.Orange);
            var data = new DataObject();
            data.SetImage(picture);
            data.SetData("PNG", Png(picture), autoConvert: false);
            return data;
        });
        Assert.Equal((ChatPasteKind.Images, 1, ""), (result.Decision.Kind, result.Images, result.Text));
    }

    [Fact]
    public async Task Browser_copy_image_html_without_text_becomes_a_picture_and_a_data_url_works_too()
    {
        await using var env = await ChatEnv.StartAsync();
        var linked = Paste(env, () =>
        {
            var data = new DataObject();
            data.SetData(DataFormats.Html, "Version:0.9\r\n<html><body><img src=\"https://example.com/a.png\"></body></html>", autoConvert: false);
            data.SetData(DataFormats.Dib, Dib(Picture(Colors.Purple)), autoConvert: false);
            return data;
        });
        Assert.Equal((ChatPasteKind.Images, 1), (linked.Decision.Kind, linked.Images));

        var embedded = Paste(env, () =>
        {
            var data = new DataObject();
            var base64 = Convert.ToBase64String(Png(Picture(Colors.Gold)).ToArray());
            data.SetData(DataFormats.Html, $"<img src=\"data:image/png;base64,{base64}\">", autoConvert: false);
            return data;
        });
        Assert.Equal((ChatPasteKind.Images, 1), (embedded.Decision.Kind, embedded.Images));
    }

    [Fact]
    public async Task Explorer_file_list_attaches_the_images_and_says_what_was_left_out()
    {
        await using var env = await ChatEnv.StartAsync();
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "uebar-paste-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var png = Path.Combine(folder, "folie.png");
            File.WriteAllBytes(png, Png(Picture(Colors.Red)).ToArray());
            var text = Path.Combine(folder, "notiz.txt");
            File.WriteAllText(text, "x");
            var result = Paste(env, () => new DataObject(DataFormats.FileDrop, new[] { png, text }));
            Assert.Equal((ChatPasteKind.Images, 1, 1), (result.Decision.Kind, result.Decision.IgnoredFiles, result.Images));
            Assert.Single(env.Ui.Toasts); // "1 file is no image …"
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Office_text_with_a_picture_pastes_the_text_and_the_hint_attaches_the_picture()
    {
        await using var env = await ChatEnv.StartAsync();
        const string paragraphs = "Erster Absatz.\r\n\r\nZweiter Absatz.";
        var (decision, before, text, hint, after, hintAfter) = Wpf.Run(() =>
        {
            var view = new ChatView(env.Service.GetEmbedded("office", "ai", "chat")!, env.Ui, windowChrome: false);
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, paragraphs);
            data.SetImage(Picture(Colors.Navy)); // Word/Excel put a picture of the selection there too
            data.SetData("PNG", Png(Picture(Colors.Navy)), autoConvert: false);
            var d = view.PasteFrom(data);
            var b = view.Session.PendingAttachments.Count;
            var t = view.Input.Text;
            var h = view.PictureHintShown;
            view.AttachHintPicture();
            return (d, b, t, h, view.Session.PendingAttachments.Count(a => a.IsImage), view.PictureHintShown);
        });

        Assert.Equal(ChatPasteKind.TextWithImageHint, decision.Kind);
        Assert.Equal((0, paragraphs, true), (before, text, hint)); // the text, all paragraphs; the picture not yet
        Assert.Equal((1, false), (after, hintAfter));                // a click on the hint attaches it
    }

    [Fact]
    public async Task Only_text_is_text_and_nothing_usable_does_nothing()
    {
        await using var env = await ChatEnv.StartAsync();
        var text = Paste(env, () => new DataObject(DataFormats.UnicodeText, "Nur Text"));
        Assert.Equal((ChatPasteKind.Text, 0, "Nur Text", false), (text.Decision.Kind, text.Images, text.Text, text.Hint));
        var nothing = Paste(env, () => new DataObject("Unbekannt", "x"));
        Assert.Equal(ChatPasteKind.Nothing, nothing.Decision.Kind);
    }

    [Fact]
    public async Task Content_of_an_action_that_waits_shows_at_once_as_an_attachment()
    {
        await using var env = await ChatEnv.StartAsync();
        byte[] png = [137, 80, 78, 71, 1];
        Assert.True(env.Service.Run(null, "ai", "ask", ContentItem.FromImage(png), new ContentActionStart { Origin = ContentOrigin.Screenshot }));
        var session = env.Ui.Shown[^1];
        Assert.Equal(png, Assert.Single(session.PendingAttachments).Png); // above the field, before sending
        Assert.Empty(env.Provider.Requests);

        Assert.True(env.Service.Run(null, "ai", "ask", new ContentItem { Files = ["C:\\a.txt"] }, new ContentActionStart { Origin = ContentOrigin.Clipboard }));
        var files = env.Ui.Shown[^1];
        Assert.Equal(["C:\\a.txt"], Assert.Single(files.PendingAttachments).Files!);
        files.RemoveAttachment(files.PendingAttachments[0].Id); // ✕
        Assert.Empty(files.PendingAttachments);

        await session.SendAsync("Was steht da?");
        Assert.Equal(png, env.Provider.Requests[^1].Content.ImagePng);
    }

    [Fact]
    public async Task Tab_and_tiles_share_one_chat_and_the_small_tile_opens_the_chat_window()
    {
        await using var env = await ChatEnv.StartAsync();
        Assert.Equal("ai/chat", ChatTiles.Key("AI", "chat"));
        Assert.Same(env.Service.GetEmbedded(ChatTiles.Key("ai", "chat"), "ai", "chat"), env.Service.GetEmbedded(ChatTiles.Key("ai", "chat"), "ai", "chat"));

        var sent = Wpf.Run(() =>
        {
            var small = new CompactChat(env.Service, "ai", new ChatElement { ActionId = "chat" });
            small.Input.Text = "Wie spät ist es in Tokio?";
            return small.Send();
        });
        Assert.True(sent);
        var window = Assert.Single(env.Ui.Shown);
        Assert.True(window.IsChat);
        Assert.True(await Wait.UntilAsync(() => env.Provider.Requests.Count == 1));
        Assert.Equal("Wie spät ist es in Tokio?", env.Provider.Requests[0].Question);
    }

    [Fact]
    public async Task Every_place_shows_the_same_actions_in_the_same_order()
    {
        await using var env = await ChatEnv.StartAsync();
        foreach (var (kind, content, pin) in new (ContentKinds, ContentItem, PinRecord)[]
        {
            (ContentKinds.Text, ContentItem.FromText("Frage?"), new PinRecord { Id = "t", Kind = PinKind.Text, Text = "Frage?", Title = "t" }),
            (ContentKinds.Image, ContentItem.FromImage([137, 80, 78, 71]), new PinRecord { Id = "i", Kind = PinKind.Image, Title = "i" }),
        })
        {
            var expected = env.Service.GetActions(kind).Where(a => !a.Action.IsChat).Select(a => a.Action.Label).ToList();
            Assert.NotEmpty(expected);

            // Win+V → Ctrl+K and the screenshot's "Actions …" both ask the core's choice popup.
            await ((IContentActions)env.Provider.Context!).ChooseContentActionAsync(content, null, default);
            Assert.Equal(expected, env.Ui.Offered[^1].Select(a => a.Action.Label));

            // The menu of a pin.
            var menu = Wpf.Run(() => PinController.ActionItems(env.Service, pin, () => [137, 80, 78, 71], env.Log, null).Select(i => (string)i.Header).ToList());
            Assert.Equal(expected, menu);

            // The quick actions in the chat (Win+Alt+C, tab, tile).
            var chat = env.Service.GetEmbedded("same-" + kind, "ai", "chat")!;
            chat.Attach(content);
            Assert.Equal(expected, chat.QuickActions().Select(a => a.Action.Label));
        }

        Assert.Equal("Frage beantworten", env.Service.GetActions(ContentKinds.Text)[0].Action.Label);
        Assert.Equal("Frage im Bild beantworten", env.Service.GetActions(ContentKinds.Image)[0].Action.Label);
    }
}

/// <summary>P3-3-Fix 1 with the real clipboard (marked, given back): a picture alone can be pasted with Ctrl+V.</summary>
[Trait("Category", "Desktop")]
public sealed class ChatPasteDesktopTests
{
    [Fact]
    public async Task A_picture_alone_on_the_clipboard_makes_paste_possible_and_attaches_it()
    {
        // The cause of the bug: the text box's Paste could not run without text, so Ctrl+V never reached the chat.
        await using var env = await ChatEnv.StartAsync();
        var (canPaste, attached) = Wpf.Run(() =>
        {
            var users = TestClipboard.Save();
            try
            {
                TestClipboard.SetPrivateImage(ChatDesktopTests.Picture(80, 50, Colors.SeaGreen));
                var (window, view) = env.ShowChat();
                var can = ApplicationCommands.Paste.CanExecute(null, view.Input);
                ApplicationCommands.Paste.Execute(null, view.Input);
                var result = (can, view.Session.PendingAttachments.Count(a => a.IsImage));
                window.Close();
                return result;
            }
            finally
            {
                TestClipboard.Restore(users);
            }
        });

        Assert.True(canPaste);
        Assert.Equal(1, attached);
    }
}

/// <summary>P3-3-Fix 1: the settings list of a plugin – standard entries are reset instead of removed, new ones show up.</summary>
public sealed class SettingListUiTests
{
    [Fact]
    public async Task Standard_entries_reset_instead_of_remove_and_a_missing_one_shows_at_the_end()
    {
        await using var env = await ChatEnv.StartAsync();
        var defaults = ModuleSettingValues.FormatList(
        [
            new Dictionary<string, string> { ["id"] = "a", ["name"] = "Alpha" },
            new Dictionary<string, string> { ["id"] = "b", ["name"] = "Beta" },
        ]);
        var field = new SettingField("actions", "Aktionen", SettingFieldKind.List, defaults)
        {
            ItemFields = [new SettingField("name", "Name", SettingFieldKind.Text)],
        };
        var path = Path.Combine(Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!, "list-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        var settings = new UeBar.Core.Settings.SettingsService(path, null, UeBar.Core.Logging.NullLogger.Instance);
        settings.Load();
        settings.SetModuleValues("ai", [("actions", """[{"id":"b","name":"Mein Beta"},{"id":"own","name":"Eigen"}]""", false)]);

        var (titles, beta, own) = Wpf.Run(() =>
        {
            var editor = new UeBar.App.Settings.ModuleFieldEditor(env.Registry, settings, env.Log, env.Registry.Find("ai")!, [field], null);
            var page = editor.Build(withTest: false);
            var headers = Buttons(page).Where(b => b.Template is not null && System.Windows.Automation.AutomationProperties.GetName(b) is { Length: > 0 }).ToList();
            var names = headers.Select(System.Windows.Automation.AutomationProperties.GetName).ToList();

            string[] Open(string title)
            {
                var header = Buttons(page).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == title);
                header.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                return [.. Buttons(page).Select(Label).Where(l => l is not null)!];
            }

            var forBeta = Open("Mein Beta");
            var reset = Buttons(page).First(b => Label(b) == UeBar.App.Localization.Loc.Get("Fields_ListReset"));
            reset.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var forOwn = Open("Eigen");
            return (names, forBeta, forOwn);
        });

        Assert.Equal(["Mein Beta", "Eigen", "Alpha"], titles); // "Alpha" was not stored yet: shown at the end
        Assert.Contains(UeBar.App.Localization.Loc.Get("Fields_ListReset"), beta);
        Assert.DoesNotContain(UeBar.App.Localization.Loc.Get("Fields_ListRemove"), beta);
        Assert.Contains(UeBar.App.Localization.Loc.Get("Fields_ListRemove"), own);
        var stored = ModuleSettingValues.ParseList(settings.GetModuleSettings("ai").GetString("actions"));
        Assert.Equal("Beta", stored.Single(e => e["id"] == "b")["name"]); // reset to its default
        Assert.Equal(["b", "own", "a"], stored.Select(e => e["id"]));
    }

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is Button button)
            {
                yield return button;
            }

            if (child is ContentControl { Content: DependencyObject content })
            {
                foreach (var inner in Buttons(content))
                {
                    yield return inner;
                }
            }

            foreach (var inner in Buttons(child))
            {
                yield return inner;
            }
        }
    }

    private static string? Label(Button button) =>
        button.Content is StackPanel panel ? panel.Children.OfType<TextBlock>().LastOrDefault()?.Text : button.Content as string;
}
