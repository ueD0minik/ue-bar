// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UeBar.App.Bar.ViewModels;
using UeBar.App.Bar.Views;
using UeBar.Sdk;

namespace UeBar.App.Tests;

/// <summary>
/// P3-3-Fix 2 with real windows: the small chat tile through the real input chain (the tile as the bar shows it, mouse
/// and keys through WPF's input manager – not the button's method), and windows that close quickly.
/// </summary>
[Trait("Category", "Desktop")]
public sealed class SmallChatTileTests
{
    [Fact]
    public async Task Typing_and_sending_in_the_small_tile_opens_the_chat_window_with_the_question()
    {
        await using var env = await ChatEnv.StartAsync();
        ChatTiles.Service = env.Service;
        ChatTiles.Host = env.Ui;
        var (opened, viaButton) = Wpf.Run(() =>
        {
            var (window, compact) = ShowTile(env);
            Click(compact.Input);
            Type(compact.Input, "Wie spät ist es in Tokio?");
            Key(compact.Input, System.Windows.Input.Key.Enter);
            var afterEnter = env.Ui.Shown.Count;

            Type(compact.Input, "Und in Wien?");
            var send = Descendants(compact).OfType<Button>().First(b => System.Windows.Automation.AutomationProperties.GetName(b) == UeBar.App.Localization.Loc.Get("Response_Send"));
            // A synthetic mouse click cannot press a button off the screen (WPF checks the real mouse position) – the
            // button is pressed like a screen reader does it, through UI Automation.
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(send).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, () => { });
            window.Close();
            return (afterEnter, env.Ui.Activated.Count);
        });

        Assert.Equal(1, opened); // Enter: the chat window opens …
        await Wait.UntilAsync(() => env.Provider.Requests.Count == 2);
        Assert.Equal((1, 2), (viaButton, env.Provider.Requests.Count));
        Assert.Equal(["Wie spät ist es in Tokio?", "Und in Wien?"], env.Provider.Requests.Select(r => r.Question));
        Assert.Equal(1, viaButton); // … the send button: the open chat comes to the front with the question
    }

    /// <summary>The tile "Claude" 4x1 as the bar draws it: TileView with its view model, off the screen.</summary>
    private static (Window Window, CompactChat Compact) ShowTile(ChatEnv env)
    {
        var model = new TileModel { Title = "Claude", TileId = "k1", ModuleId = "ai" };
        model.Elements.Add(new ChatElement { Id = "chat", ActionId = "chat" });
        var vm = new TileViewModel(model, new TileSize(4, 1), 0, 0, 398, 92, env.Registry, env.Log, new TileConfig { Id = "k1", Module = "ai", Type = "ai.chat", Size = new TileSize(4, 1) });
        var tile = new TileView { DataContext = vm, Width = 398, Height = 92 };
        var window = new Window { Content = tile, Width = 420, Height = 120, Left = -3000, Top = -3000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        window.Show();
        window.UpdateLayout();
        window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Loaded, () => { });
        var compact = Descendants(tile).OfType<CompactChat>().Single();
        return (window, compact);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var inner in Descendants(child))
            {
                yield return inner;
            }
        }
    }

    /// <summary>A left click on the element through the input manager: Preview/MouseDown, then Up – like the mouse.</summary>
    internal static void Click(UIElement target)
    {
        var timestamp = Environment.TickCount;
        foreach (var routed in new[] { Mouse.PreviewMouseDownEvent, Mouse.PreviewMouseUpEvent })
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, timestamp++, MouseButton.Left) { RoutedEvent = routed, Source = target };
            InputManager.Current.ProcessInput(args);
        }
    }

    internal static void Type(UIElement target, string text)
    {
        target.Focus();
        var composition = new TextComposition(InputManager.Current, target, text);
        TextCompositionManager.StartComposition(composition);
    }

    internal static void Key(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual(target)!;
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = target });
    }
}

/// <summary>P3-3-Fix 2: windows that close quickly, also from their own (de)activation, never throw.</summary>
[Trait("Category", "Desktop")]
public sealed class WindowClosingTests
{
    [Fact]
    public void Opening_switching_and_closing_quickly_throws_nothing()
    {
        var errors = Wpf.Run(() =>
        {
            var found = new List<Exception>();
            void OnError(object? sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                found.Add(e.Exception);
                e.Handled = true;
            }

            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += OnError;
            try
            {
                byte[] png = UeBar.App.ContentActions.ChatImages.Encode(ChatDesktopTests.Picture(40, 30, Colors.Teal));
                for (var i = 0; i < 6; i++)
                {
                    var image = new UeBar.App.ContentActions.ImageViewWindow(png) { Left = -3000, Top = -3000, ShowActivated = false };
                    image.Show();
                    var other = new Window { Left = -3000, Top = -2800, Width = 50, Height = 50, ShowActivated = false, ShowInTaskbar = false };
                    other.Show();
                    image.Activate();
                    other.Activate(); // the image view loses the focus → it closes (later)
                    UeBar.App.Infrastructure.SafeWindows.CloseLater(image);
                    UeBar.App.Infrastructure.SafeWindows.Close(image); // closed directly while a close waits
                    other.Close();
                    dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
                }

                // The pattern of the crash: closing again from inside the window's own closing.
                var window = UeBar.App.Infrastructure.SafeWindows.Track(new Window { Left = -3000, Top = -3000, ShowActivated = false, ShowInTaskbar = false });
                window.Closing += (_, _) => UeBar.App.Infrastructure.SafeWindows.Close(window);
                window.Deactivated += (_, _) => UeBar.App.Infrastructure.SafeWindows.CloseLater(window);
                window.Show();
                window.Close();
                Assert.False(UeBar.App.Infrastructure.SafeWindows.Show(window)); // a closed window is not shown again
                dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
                return found;
            }
            finally
            {
                dispatcher.UnhandledException -= OnError;
            }
        });

        Assert.Empty(errors);
    }
}

/// <summary>P3-3-Fix 2: the single pictures of a Word or browser selection instead of the picture of the whole selection.</summary>
public sealed class DocumentPictureTests
{
    private static byte[] Png(Color color) => UeBar.App.ContentActions.ChatImages.Encode(ChatDesktopTests.Picture(30, 20, color));

    /// <summary>Clipboard of Word: text, the picture of the whole selection, and HTML with every picture twice (VML and img).</summary>
    private static DataObject Word(string folder, params Color[] pictures)
    {
        var html = new System.Text.StringBuilder("Version:0.9\r\nStartHTML:000\r\n<html><body><p>Absatz eins</p>");
        for (var i = 0; i < pictures.Length; i++)
        {
            var file = System.IO.Path.Combine(folder, $"clip_image{i + 1:000}.png");
            System.IO.File.WriteAllBytes(file, Png(pictures[i]));
            var url = new Uri(file).AbsoluteUri;
            html.Append($"<!--[if gte vml 1]><v:shape><v:imagedata src=\"{url}\" o:title=\"\"/></v:shape><![endif]--><![if !vml]><img width=30 height=20 src=\"{url}\" v:shapes=\"Grafik{i}\"><![endif]>");
        }

        html.Append("<p>Absatz zwei</p></body></html>");
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "Absatz eins\r\nAbsatz zwei");
        data.SetData(DataFormats.Html, html.ToString(), autoConvert: false);
        data.SetImage(ChatDesktopTests.Picture(200, 100, Colors.White)); // Word's picture of the selection
        return data;
    }

    private static (int HintCount, byte[][] Attached, string Text) Paste(ChatEnv env, DataObject data) => Wpf.Run(() =>
    {
        var view = new UeBar.App.ContentActions.ChatView(env.Service.GetEmbedded("doc-" + Guid.NewGuid().ToString("N"), "ai", "chat")!, env.Ui, windowChrome: false);
        view.PasteFrom(data);
        var count = view.PictureHintCount;
        view.AttachHintPicture();
        return (count, view.Session.PendingAttachments.Where(a => a.IsImage).Select(a => a.Png!).ToArray(), view.Input.Text);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Word_text_with_pictures_attaches_each_picture_in_order(int pictures)
    {
        await using var env = await ChatEnv.StartAsync();
        var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "uebar-word-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            Color[] colors = [.. new[] { Colors.Red, Colors.Blue }.Take(pictures)];
            var (count, attached, text) = Paste(env, Word(folder, colors));
            Assert.Equal("Absatz eins\r\nAbsatz zwei", text);
            Assert.Equal(pictures, count); // 0: Word's picture of the text is no picture of the document – no hint
            Assert.Equal(colors.Select(Png), attached); // the files themselves, in the order of the document, each once
        }
        finally
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Rtf_pictures_are_taken_when_the_html_has_none()
    {
        await using var env = await ChatEnv.StartAsync();
        var red = Png(Colors.Red);
        var green = Png(Colors.Green);
        var rtf = @"{\rtf1\ansi{\fonttbl\f0 Arial;}Text {\*\shppict{\pict{\*\picprop}\picw30\pich20\pngblip " + Convert.ToHexString(red)
            + @"}}{\nonshppict{\pict\wmetafile8\picw30 0102030405060708}} mehr {\pict\jpegblip\picw1 " + Convert.ToHexString(green) + "}}";
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "Text mehr");
        data.SetData(DataFormats.Rtf, rtf, autoConvert: false);
        data.SetImage(ChatDesktopTests.Picture(80, 40, Colors.White));
        var (count, attached, _) = Paste(env, data);
        Assert.Equal(2, count);
        Assert.Equal([red, green], attached); // the metafile copy is left out
    }

    [Fact]
    public async Task Browser_selection_takes_data_pictures_and_loads_nothing_from_the_network()
    {
        await using var env = await ChatEnv.StartAsync();
        var red = Png(Colors.Red);
        var html = $"<p>Text</p><img src=\"https://example.com/remote.png\"><img src=\"data:image/png;base64,{Convert.ToBase64String(red)}\"><img src='data:image/png;base64,{Convert.ToBase64String(red)}'>";
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "Text");
        data.SetData(DataFormats.Html, html, autoConvert: false);
        data.SetImage(ChatDesktopTests.Picture(80, 40, Colors.White));
        var (count, attached, _) = Paste(env, data);
        Assert.Equal(1, count); // the network picture is left out, the same data picture once
        Assert.Equal([red], attached);
    }
}

/// <summary>P3-3-Fix 2: chat windows, chats in tiles and image views are freed after closing – no steady growth.</summary>
[Trait("Category", "Desktop")]
public sealed class ChatMemoryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static long PrivateAfterCleanUp()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.PrivateMemorySize64 / (1024 * 1024);
    }

    [Fact]
    public async Task Twenty_chat_windows_with_pictures_are_freed_after_closing()
    {
        await using var env = await ChatEnv.StartAsync();
        long before = 0;
        var ui = Wpf.Run(() => new UeBar.App.ContentActions.ContentActionUi(System.Windows.Threading.Dispatcher.CurrentDispatcher, null!, null!, null!, null!, env.Log));
        var picture = UeBar.App.ContentActions.ChatImages.Encode(ChatDesktopTests.Picture(1200, 800, Colors.CadetBlue));

        var weak = new List<WeakReference>();
        for (var i = 0; i < 22; i++)
        {
            if (i == 2)
            {
                before = PrivateAfterCleanUp(); // after two rounds WPF has loaded what it needs once (rendering, fonts)
            }

            Assert.True(env.Service.Run(null, "ai", "ask", ContentItem.FromImage(picture), new ContentActionStart { Origin = ContentOrigin.Screenshot }));
            var session = env.Ui.Shown[^1];
            weak.Add(Wpf.Run(() =>
            {
                // The chat window off the screen and without the focus (the user keeps working).
                var window = new UeBar.App.ContentActions.ChatWindow(session, ui) { Left = -3000, Top = -3000, ShowActivated = false };
                window.Show();
                window.View.Update();
                var image = new UeBar.App.ContentActions.ImageViewWindow(picture) { Left = -3000, Top = -3000, ShowActivated = false };
                image.Show();
                UeBar.App.Infrastructure.SafeWindows.Close(image);
                UeBar.App.Infrastructure.SafeWindows.Close(window);
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
                return new WeakReference(window);
            }));
        }

        Assert.All(env.Ui.Shown, s => Assert.True(s.IsDisposed)); // closing forgot every conversation

        // A chat in a tile, drawn and taken away again (tab switch) ten times.
        var tileChat = env.Service.GetEmbedded("ai/chat", "ai", "chat")!;
        for (var i = 0; i < 10; i++)
        {
            weak.Add(Wpf.Run(() =>
            {
                var view = new UeBar.App.ContentActions.ChatView(tileChat, (UeBar.App.ContentActions.IChatHost)env.Ui, windowChrome: false);
                var window = new Window { Content = view, Left = -3000, Top = -3000, ShowActivated = false, ShowInTaskbar = false, Width = 400, Height = 300 };
                window.Show();
                window.Content = null; // the tile goes away
                window.Close();
                return new WeakReference(view);
            }));
        }

        for (var round = 0; round < 5 && weak.Any(w => w.IsAlive); round++)
        {
            Wpf.Run(() =>
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
                return 0;
            });
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.Equal(0, weak.Count(w => w.IsAlive));
        Assert.Empty(Wpf.Run(() => Application.Current.Windows.OfType<UeBar.App.ContentActions.ChatWindow>().ToList()));
        var after = PrivateAfterCleanUp();
        output.WriteLine($"Private memory of the test process: {before} MB before, {after} MB after 20 chat windows with pictures and the clean-up");
        Assert.True(after - before < 15, $"{before} MB → {after} MB"); // no steady growth
    }
}
