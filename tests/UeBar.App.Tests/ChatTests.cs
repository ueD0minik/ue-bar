// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UeBar.App.Bar.Edit;
using UeBar.App.ContentActions;
using UeBar.App.Infrastructure;
using UeBar.Bar;
using UeBar.Core.Bus;
using UeBar.Core.Layout;
using UeBar.Core.Modules;
using UeBar.Core.Settings;
using UeBar.Sdk;

namespace UeBar.App.Tests;

/// <summary>
/// P3-3 with real windows and the real clipboard (marked, the user's content comes back): paragraphs in the chat field,
/// one line in one-line fields, images by Ctrl+V, drag and drop and file, the chat not drawn while hidden.
/// </summary>
[Trait("Category", "Desktop")]
public sealed class ChatDesktopTests
{
    private const string ThreeParagraphs = "Erster Absatz aus Word.\r\n\r\nZweiter Absatz mit mehr Text.\r\n\r\nDritter Absatz.";

    [Fact]
    public async Task Three_paragraphs_are_pasted_whole_into_the_chat_and_as_one_line_into_a_one_line_field()
    {
        await using var env = await ChatEnv.StartAsync();
        var (chat, line) = Wpf.Run(() =>
        {
            TextInputBehavior.Register();
            var users = TestClipboard.Save();
            try
            {
                TestClipboard.SetPrivate(ThreeParagraphs);
                var (window, view) = env.ShowChat();
                var single = new TextBox { AcceptsReturn = false };
                ((Grid)((Border)window.Content).Child).Children.Add(single);
                window.UpdateLayout();
                view.Input.Paste();
                single.Paste();
                var result = (view.Input.Text, single.Text);
                window.Close();
                return result;
            }
            finally
            {
                TestClipboard.Restore(users);
            }
        });

        Assert.Equal(ThreeParagraphs, chat);
        Assert.Equal("Erster Absatz aus Word. Zweiter Absatz mit mehr Text. Dritter Absatz.", line);
    }

    [Fact]
    public async Task Enter_sends_and_the_field_takes_new_lines()
    {
        await using var env = await ChatEnv.StartAsync();
        var (lines, sentText, after) = Wpf.Run(() =>
        {
            var (window, view) = env.ShowChat();
            view.FocusInput();
            view.Input.Text = "Zeile 1";
            view.Input.CaretIndex = view.Input.Text.Length;
            EditingCommands.EnterParagraphBreak.Execute(null, view.Input); // what Shift+Enter does in a field that takes returns
            view.Input.SelectedText = "Zeile 2";
            var text = view.Input.Text;
            Press(window, view.Input, Key.Enter);
            var result = (text.Split('\n').Length, text, view.Input.Text);
            window.Close();
            return result;
        });

        Assert.Equal(2, lines);
        Assert.Equal("", after);
        Assert.True(await Wait.UntilAsync(() => env.Provider.Requests.Count == 1));
        Assert.Equal(sentText.Trim(), env.Provider.Requests[0].Question);
        Assert.Equal(TextInputRules.ChatInputMaxLines, Wpf.Run(() => env.ShowChat().View.Input.MaxLines));
    }

    [Fact]
    public async Task An_image_on_the_clipboard_is_attached_by_ctrl_v_and_sent_with_the_question()
    {
        await using var env = await ChatEnv.StartAsync();
        var attached = Wpf.Run(() =>
        {
            var users = TestClipboard.Save();
            try
            {
                TestClipboard.SetPrivateImage(Picture(320, 200, Colors.CornflowerBlue));
                var (window, view) = env.ShowChat();
                view.FocusInput();
                ApplicationCommands.Paste.Execute(null, view.Input);
                var result = (view.Session.PendingAttachments.Count, view.Input.Text);
                view.Input.Text = "Was zeigt der Screenshot?";
                Press(window, view.Input, Key.Enter);
                window.Close();
                return result;
            }
            finally
            {
                TestClipboard.Restore(users);
            }
        });

        Assert.Equal((1, ""), attached); // the picture, no text pasted
        Assert.True(await Wait.UntilAsync(() => env.Provider.Requests.Count == 1));
        var request = env.Provider.Requests[0];
        Assert.Equal("Was zeigt der Screenshot?", request.Question);
        var png = Assert.Single(request.Content.AllImages);
        Assert.Equal((byte)0x89, png[0]); // PNG
    }

    [Fact]
    public async Task Images_by_drag_and_drop_and_by_file_and_the_x_removes_one()
    {
        await using var env = await ChatEnv.StartAsync();
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "uebar-chat-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var jpg = Path.Combine(folder, "folie.jpg");
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Picture(200, 100, Colors.Orange)));
            using (var file = File.Create(jpg))
            {
                encoder.Save(file);
            }

            var text = Path.Combine(folder, "notiz.txt");
            File.WriteAllText(text, "kein Bild");
            var (dropped, chosen, afterRemove) = Wpf.Run(() =>
            {
                var (window, view) = env.ShowChat();
                var drop = new DataObject(DataFormats.FileDrop, new[] { jpg, text });
                var fromDrop = view.AttachImages(drop); // only the image file
                var fromFile = view.AttachPrepared(ChatImages.FromFile(jpg), "folie.jpg");
                var first = view.Session.PendingAttachments[0];
                view.Session.RemoveAttachment(first.Id);
                var left = view.Session.PendingAttachments.Count;
                window.Close();
                return (fromDrop, fromFile, left);
            });

            Assert.Equal((1, true, 1), (dropped, chosen, afterRemove));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_chat_draws_nothing_while_hidden_and_catches_up_when_shown()
    {
        await using var env = await ChatEnv.StartAsync();
        var (hidden, shown) = Wpf.Run(() =>
        {
            var (window, view) = env.ShowChat();
            window.Hide(); // like the bar going in
            var before = view.Renders;
            view.Session.Attach(ChatAttachment.FromText("Etwas"));
            view.Session.Attach(ChatAttachment.FromText("Noch etwas"));
            Flush(window);
            var whileHidden = view.Renders - before;
            window.Show();
            Flush(window);
            var afterShow = view.Renders - before;
            window.Close();
            return (whileHidden, afterShow);
        });

        Assert.Equal(0, hidden);
        Assert.Equal(1, shown);
    }

    [Fact]
    public async Task Nothing_of_a_chat_is_written_to_disk()
    {
        var data = Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!;
        var before = Files(data).Concat(Files(Path.GetTempPath(), "*.png")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await using var env = await ChatEnv.StartAsync();
        Wpf.Run(() =>
        {
            var (window, view) = env.ShowChat();
            view.AttachPrepared(ChatImages.FromBitmap(Picture(100, 100, Colors.Green)), null);
            view.Input.Text = "Geheim";
            Press(window, view.Input, Key.Enter);
            window.Close();
            return 0;
        });
        Assert.True(await Wait.UntilAsync(() => env.Provider.Requests.Count == 1));

        var added = Files(data).Concat(Files(Path.GetTempPath(), "*.png")).Where(f => !before.Contains(f)).ToList();
        Assert.DoesNotContain(added, f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.Contains("transcript", StringComparison.OrdinalIgnoreCase) || f.Contains("chat", StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> Files(string folder, string pattern = "*")
    {
        try
        {
            return Directory.EnumerateFiles(folder, pattern, folder == Path.GetTempPath() ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static BitmapSource Picture(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (color.B, color.G, color.R, 255);
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Flush(Window window) =>
        window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });

    /// <summary>A key straight to the element – the test window never takes the focus from the user.</summary>
    private static void Press(Window window, IInputElement target, Key key)
    {
        var source = PresentationSource.FromVisual(window) ?? throw new InvalidOperationException("The window is not shown yet");
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }
}

/// <summary>P3-3 without a window on the screen: Win+Alt+C, tab templates in edit mode, the limit of images.</summary>
public sealed class ChatLogicTests
{
    [Fact]
    public async Task Win_alt_c_opens_the_chat_without_marking_and_attaches_marked_text_to_the_open_one()
    {
        await using var env = await ChatEnv.StartAsync();
        var chat = env.Service.FindChat()!;

        Assert.True(SelectionAction.OpenChat(env.Service, chat, null, null)); // nothing marked: an empty chat
        var session = Assert.Single(env.Ui.Shown);
        Assert.Empty(session.PendingAttachments);
        Assert.False(session.HasStarted);

        var word = new PasteTarget(4711) { Title = "Dokument – Word" };
        Assert.True(SelectionAction.OpenChat(env.Service, chat, "Markierter Satz", word)); // chat open: attached there
        Assert.Single(env.Ui.Shown);
        Assert.Equal([session], env.Ui.Activated);
        var attachment = Assert.Single(session.PendingAttachments);
        Assert.Equal(("Markierter Satz", "Dokument – Word"), (attachment.Text, attachment.Title));
        Assert.Same(word, session.PasteTarget);
        Assert.Empty(env.Provider.Requests); // nothing goes out until the user sends

        session.Dispose();
        Assert.True(SelectionAction.OpenChat(env.Service, chat, "Neuer Text", word)); // closed before: a new chat with the text
        Assert.Equal("Neuer Text", Assert.Single(env.Ui.Shown[1].PendingAttachments).Text);
    }

    [Fact]
    public async Task New_tab_offers_the_plugins_templates_and_adds_one_as_a_normal_tab()
    {
        await using var env = await ChatEnv.StartAsync();
        var (choices, tabName, tile) = Wpf.Run(() =>
        {
            var editor = new LayoutEditor(new LayoutDocument(), new DeviceLayout());
            var edit = new EditSessionViewModel(editor, env.Registry, env.Log, "PC", [], []);
            edit.AddTabCommand.Execute(null);
            var offered = edit.TabTemplateChoices.Select(c => c.Name).ToList();
            var open = edit.IsChoosingTab;
            edit.AddTemplateTabCommand.Execute(edit.TabTemplateChoices[0]);
            var tab = editor.FindTab(edit.SelectedTabId!)!;
            return (open ? offered : [], tab.Name, tab.Tiles.Single());
        });

        Assert.Equal(["Claude"], choices);
        Assert.Equal("Claude", tabName);
        Assert.Equal(("ai", "ai.chatpanel"), (tile.Module, tile.Type));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void A_big_image_is_scaled_below_5_MB_and_a_hopeless_one_is_refused()
    {
        var (scaled, refused) = Wpf.Run(() =>
        {
            // 4000×3000 with a noisy part: too big as PNG, fine at 2000 px.
            var big = Noise(4000, 3000, noisy: 1500);
            var a = ChatImages.FromBitmap(big);
            var b = ChatImages.FromBitmap(Noise(3000, 3000, noisy: 3000)); // noise everywhere: too big also scaled down
            return (a, b);
        });

        Assert.True(scaled.WasScaled);
        Assert.InRange(scaled.Png!.Length, 1, ChatLimits.MaxImageBytes);
        Assert.Null(refused.Png);
        Assert.Contains("5 MB", refused.Problem!, StringComparison.Ordinal);
    }

    private static BitmapSource Noise(int width, int height, int noisy)
    {
        var random = new Random(7);
        var pixels = new byte[width * height * 3];
        Array.Fill(pixels, (byte)255);
        for (var y = 0; y < Math.Min(noisy, height); y++)
        {
            random.NextBytes(pixels.AsSpan(y * width * 3, Math.Min(noisy, width) * 3));
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, pixels, width * 3);
        bitmap.Freeze();
        return bitmap;
    }
}

/// <summary>A running chat plugin, the core's content actions and a recording UI.</summary>
internal sealed class ChatEnv : IAsyncDisposable
{
    private ChatEnv()
    {
        var guard = new ModuleGuard(Log);
        Registry = new ModuleRegistry(guard, new ModuleBus(guard, new GrantListPermissionPolicy([]), Log), Log, new InMemoryModuleStateStore(), Path.Combine(Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!, "chat-" + Guid.NewGuid().ToString("N")[..8]));
        Service = new ContentActionService(Registry, Log) { Ui = Ui };
        Registry.Host.ContentActions = Service;
    }

    public PinActionAndIconTests.ListLog Log { get; } = new();

    public ModuleRegistry Registry { get; }

    public ContentActionService Service { get; }

    public ChatUi Ui { get; } = new();

    public ChatPlugin Provider { get; } = new();

    public static async Task<ChatEnv> StartAsync()
    {
        var env = new ChatEnv();
        env.Registry.Register(env.Provider);
        await env.Registry.StartAllAsync();
        return env;
    }

    /// <summary>A window with the chat of the plugin (off the screen, without taking the focus from the user).</summary>
    public (Window Window, ChatView View) ShowChat()
    {
        // The same chat as in a tile (one per key) – the window rule "one chat window" stays out of the way.
        var chat = Service.GetEmbedded("test-" + Guid.NewGuid().ToString("N"), "ai", "chat")!;
        var view = new ChatView(chat, Ui, windowChrome: true);
        var grid = new Grid();
        grid.Children.Add(view);
        var window = new Window
        {
            Width = 600,
            Height = 500,
            Left = -3000,
            Top = -3000,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Content = new Border { Child = grid },
        };
        window.Show();
        window.UpdateLayout();
        return (window, view);
    }

    public ValueTask DisposeAsync() => Registry.DisposeAsync();

    internal sealed class ChatUi : IHostContentActionUi, IChatHost
    {
        public List<ContentActionSession> Shown { get; } = [];

        public List<ContentActionSession> Activated { get; } = [];

        public List<string> Toasts { get; } = [];

        /// <summary>The lists the choice popup was given (P3-3-Fix 1: the same everywhere).</summary>
        public List<IReadOnlyList<ContentActionEntry>> Offered { get; } = [];

        public Task<ContentActionEntry?> ChooseAsync(IReadOnlyList<ContentActionEntry> actions, ContentItem content, ContentActionStart start, CancellationToken cancellationToken)
        {
            Offered.Add(actions);
            return Task.FromResult<ContentActionEntry?>(null);
        }

        public void Show(ContentActionSession session) => Shown.Add(session);

        public void Activate(ContentActionSession session) => Activated.Add(session);

        public Task<bool> CopyAsync(string text) => Task.FromResult(true);

        public bool Pin(string text, string title) => true;

        public void Toast(string text) => Toasts.Add(text);

        public Task<byte[]?> PickScreenAreaAsync(Window? hide) => Task.FromResult<byte[]?>(null);

        public void ShowImage(byte[] png, Window? owner)
        {
        }
    }

    internal sealed class ChatPlugin : IModule, IContentActionProvider, ITabTemplateProvider
    {
        public string Id => "ai";

        public string DisplayName => "AI";

        public string Icon => "U+E8BD";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public List<ContentActionRequest> Requests { get; } = [];

        public IReadOnlyList<ContentActionInfo> ContentActions =>
        [
            new("textanswer", "Frage beantworten", ContentKinds.Text),
            new("answer", "Frage im Bild beantworten", ContentKinds.Image),
            new("ask", "Fragen …", ContentKinds.Text | ContentKinds.Image | ContentKinds.Files) { AsksQuestion = true },
            new("sum", "Zusammenfassen", ContentKinds.Text | ContentKinds.Image),
            new("chat", "Chat", ContentKinds.None) { IsChat = true },
        ];

        public IReadOnlyList<TabTemplate> TabTemplates =>
            [new("claude", "Claude") { Icon = "U+E8BD", Tiles = [new TileConfig { Type = "ai.chatpanel", Size = new TileSize(6, 4) }] }];

        public IModuleContext? Context { get; private set; }

        public Task StartAsync(IModuleContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RunContentActionAsync(ContentActionRequest request, IContentResponse response, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            response.Append("Antwort");
            return Task.CompletedTask;
        }
    }
}
