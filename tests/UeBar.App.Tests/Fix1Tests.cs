// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UeBar.App.Bar.Converters;
using UeBar.App.Infrastructure;
using UeBar.App.Pins;
using UeBar.App.Settings;
using UeBar.Bar;
using UeBar.Core.Bus;
using UeBar.Core.Logging;
using UeBar.Core.Modules;
using UeBar.Core.Pins;
using UeBar.Core.Settings;
using UeBar.Sdk;

namespace UeBar.App.Tests;

/// <summary>P3-1-Fix 1 without a window on the screen: the pin menu's actions and the symbols.</summary>
public sealed class PinActionAndIconTests
{
    [Fact]
    public async Task Text_pin_menu_shows_the_text_actions_and_a_click_starts_one_with_the_text()
    {
        await using var env = await Env.StartAsync();
        var pin = new PinRecord { Id = "p1", Kind = PinKind.Text, Text = "Notiz im Pin", Title = "Notiz" };
        var (labels, glyphs) = Wpf.Run(() =>
        {
            var items = PinController.ActionItems(env.Service, pin, () => null, env.Log, env.Notices.Add);
            Click(items[0]);
            return (items.Select(i => (string)i.Header).ToList(), items.Select(i => (string)i.Tag).ToList());
        });

        Assert.Equal(["Zusammenfassen", "Fragen …"], labels);
        Assert.All(glyphs, g => Assert.True(g.Length == 1 && g[0] is >= '' and <= '', $"not a glyph: {g}"));
        Assert.True(await Wait.UntilAsync(() => env.Ui.Shown.Count == 1));
        Assert.Equal(("sum", "Notiz im Pin", ContentOrigin.Pin), (env.Ui.Shown[0].Action.Action.Id, env.Ui.Shown[0].Content.Text, env.Ui.Shown[0].Start.Origin));
        Assert.Empty(env.Notices);
        Assert.Contains(env.Log.Lines, l => l.Contains("Pin action ai/sum started (Text)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Image_pin_menu_shows_the_image_actions_and_a_click_sends_the_picture()
    {
        await using var env = await Env.StartAsync();
        var pin = new PinRecord { Id = "p2", Kind = PinKind.Image, Title = "Folie" };
        byte[] png = [137, 80, 78, 71];
        var labels = Wpf.Run(() =>
        {
            var items = PinController.ActionItems(env.Service, pin, () => png, env.Log, env.Notices.Add);
            Click(items.Single(i => (string)i.Header == "Fragen …"));
            return items.Select(i => (string)i.Header).ToList();
        });

        Assert.Equal(["Fragen …", "Text aus Bild"], labels);

        // P3-3-Fix 1: "Ask …" waits for the question – the picture shows at once as an attachment above the field.
        var session = Assert.Single(env.Ui.Shown);
        Assert.Equal(png, Assert.Single(session.PendingAttachments).Png);
        Assert.True(session.Content.IsEmpty);
    }

    [Fact]
    public async Task An_action_that_cannot_start_says_so_visibly_and_in_the_log()
    {
        await using var env = await Env.StartAsync();
        var image = new PinRecord { Id = "p3", Kind = PinKind.Image, Title = "kaputt" };
        Wpf.Run(() =>
        {
            var items = PinController.ActionItems(env.Service, image, () => null, env.Log, env.Notices.Add); // no picture
            Click(items[0]);
            return 0;
        });
        Assert.Single(env.Notices);
        Assert.Contains(env.Log.Lines, l => l.Contains("has no Image content", StringComparison.Ordinal));

        // The plugin stopped between opening the menu and the click.
        var text = new PinRecord { Id = "p4", Kind = PinKind.Text, Text = "x" };
        var items = Wpf.Run(() => PinController.ActionItems(env.Service, text, () => null, env.Log, env.Notices.Add));
        await env.Registry.StopModuleAsync("ai");
        Wpf.Run(() =>
        {
            Click(items[0]);
            return 0;
        });
        Assert.Equal(2, env.Notices.Count);
        Assert.Contains(ContentActionProblem.ActionGone, env.Ui.Problems);
        Assert.Contains(env.Log.Lines, l => l.Contains("could not start", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_symbol_of_the_app_exists_in_the_icon_font_of_windows_10_and_11()
    {
        // Segoe MDL2 Assets is on every Windows 10/11 (Segoe Fluent Icons, used first, only on 11) – a code point
        // missing there would show as a box on Windows 10.
        var font = new GlyphTypeface(new Uri(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segmdl2.ttf")));
        var missing = new List<string>();
        foreach (var (code, file) in SourceGlyphs())
        {
            if (!font.CharacterToGlyphMap.ContainsKey(code))
            {
                missing.Add($"U+{code:X4} in {file}");
            }
        }

        Assert.True(missing.Count == 0, "Symbols without a glyph: " + string.Join(", ", missing.Distinct()));
        Assert.True(SourceGlyphs().Select(g => g.Code).Distinct().Count() > 50, "the scan found the symbols");
    }

    [Fact]
    public void Symbols_go_through_the_central_place_never_as_plain_hex_text()
    {
        // The pin bug: Tag = "E8BD" showed the text in the icon font (boxes) instead of the glyph.
        var bare = new Regex(@"\b(Tag|Glyph|Icon|Text)\s*=\s*""[0-9A-Fa-f]{4}""");
        var found = SourceFiles().Where(f => bare.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToList();
        Assert.True(found.Count == 0, "Icon as hex text: " + string.Join(", ", found));

        Assert.Equal("", IconGlyphs.Get("U+E8BD"));
        Assert.Equal(IconGlyphs.Fallback, IconGlyphs.Get("E8BD"));
        Assert.Equal(IconGlyphs.Fallback, IconGlyphs.Get("no such icon"));
    }

    internal static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static IEnumerable<string> SourceFiles()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "UeBar.sln")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        return new[] { "src", "plugins" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
                && !Regex.IsMatch(f, @"[\\/](bin|obj|tests)[\\/]"));
    }

    private static IEnumerable<(int Code, string File)> SourceGlyphs()
    {
        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            foreach (Match m in Regex.Matches(text, @"U\+([0-9A-Fa-f]{4})|&#x([0-9A-Fa-f]{4});|\\u([0-9A-Fa-f]{4})"))
            {
                var hex = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                var code = Convert.ToInt32(hex, 16);
                if (code is >= 0xE000 and <= 0xF8FF)
                {
                    yield return (code, name);
                }
            }

            foreach (var c in text.Where(c => c is >= '' and <= ''))
            {
                yield return (c, name);
            }
        }
    }

    // ------------------------------------------------------------------ support

    private sealed class Env : IAsyncDisposable
    {
        private Env()
        {
            Guard = new ModuleGuard(Log);
            Registry = new ModuleRegistry(Guard, new ModuleBus(Guard, new GrantListPermissionPolicy([]), Log), Log, new InMemoryModuleStateStore(), TestIsolationFolder());
            Service = new ContentActionService(Registry, Log) { Ui = Ui };
            Registry.Host.ContentActions = Service;
        }

        public ListLog Log { get; } = new();

        public ModuleGuard Guard { get; }

        public ModuleRegistry Registry { get; }

        public ContentActionService Service { get; }

        public RecordingUi Ui { get; } = new();

        public List<string> Notices { get; } = [];

        public static async Task<Env> StartAsync()
        {
            var env = new Env();
            env.Registry.Register(new Provider());
            await env.Registry.StartAllAsync();
            return env;
        }

        public ValueTask DisposeAsync() => Registry.DisposeAsync();

        private static string TestIsolationFolder() => Path.Combine(Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!, "pin-actions-" + Guid.NewGuid().ToString("N")[..8]);
    }

    internal sealed class RecordingUi : IHostContentActionUi
    {
        public List<ContentActionSession> Shown { get; } = [];

        public List<ContentActionProblem> Problems { get; } = [];

        public Task<ContentActionEntry?> ChooseAsync(IReadOnlyList<ContentActionEntry> actions, ContentItem content, ContentActionStart start, CancellationToken cancellationToken) =>
            Task.FromResult<ContentActionEntry?>(null);

        public void Show(ContentActionSession session) => Shown.Add(session);

        public void ShowProblem(ContentActionProblem problem, string? actionLabel) => Problems.Add(problem);
    }

    internal sealed class ListLog : IUeLogger
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public void Log(LogLevel level, string? moduleId, string message, Exception? exception = null)
        {
            lock (_lines)
            {
                _lines.Add($"[{level}] {message}");
            }
        }
    }

    private sealed class Provider : IModule, IContentActionProvider
    {
        public string Id => "ai";

        public string DisplayName => "AI";

        public string Icon => "Puzzle";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public IReadOnlyList<ContentActionInfo> ContentActions =>
        [
            new("sum", "Zusammenfassen", ContentKinds.Text) { Icon = "U+E8A4" },
            new("ask", "Fragen …", ContentKinds.Text | ContentKinds.Image) { Icon = "U+E8BD", AsksQuestion = true },
            new("ocr", "Text aus Bild", ContentKinds.Image),
        ];

        public Task StartAsync(IModuleContext context, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RunContentActionAsync(ContentActionRequest request, IContentResponse response, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>
/// P3-1-Fix 1 with real windows (category "Desktop"): the own window name in every title, live; and while the capture
/// protection is on, the windows leave the window lists (tool window) – without moving or losing the focus.
/// </summary>
[Trait("Category", "Desktop")]
public sealed class WindowListAndNameTests
{
    private const long ToolWindow = 0x80;
    private const long AppWindow = 0x40000;

    [Fact]
    public void Window_titles_follow_the_own_name_live_and_fall_back_to_ue_bar()
    {
        var titles = Wpf.Run(() =>
        {
            WindowNames.Register();
            WindowNames.Set(null);
            var dialog = new UeDialog("Info", null, DialogKind.Info, DialogButtons.Ok, false, null, null) { ShowActivated = false, Left = -3000, Top = -3000 };
            var named = new UeDialog("Frage", "Layout importieren", DialogKind.Question, DialogButtons.YesNo, false, null, null) { ShowActivated = false, Left = -3000, Top = -3000 };
            var plain = new Window { ShowActivated = false, Left = -3000, Top = -3000, Width = 100, Height = 100, WindowStyle = WindowStyle.None, ShowInTaskbar = false };
            dialog.Show();
            named.Show();
            WindowNames.Apply(plain, "Pin"); // as the pin windows do
            plain.Show();
            var before = (dialog.Title, named.Title, plain.Title);
            WindowNames.Set("  Space   Shuttle  ");
            var after = (dialog.Title, named.Title, plain.Title);
            WindowNames.Set(new string('x', 80));
            var longName = dialog.Title;
            WindowNames.Set("");
            var reset = dialog.Title;
            dialog.Close();
            named.Close();
            plain.Close();
            return (before, after, longName, reset);
        });

        Assert.Equal(("ue Bar", "ue Bar – Layout importieren", "ue Bar – Pin"), titles.before);
        Assert.Equal(("Space Shuttle", "Space Shuttle – Layout importieren", "Space Shuttle – Pin"), titles.after);
        Assert.Equal(WindowTitles.MaxLength, titles.longName.Length);
        Assert.Equal("ue Bar", titles.reset);
    }

    [Fact]
    public void While_protected_windows_leave_alt_tab_and_the_taskbar_and_come_back_without_moving()
    {
        var result = Wpf.Run(() =>
        {
            var settings = new SettingsService(Path.Combine(Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!, "lists-" + Guid.NewGuid().ToString("N")[..8] + ".json"), null, NullLogger.Instance);
            settings.Load();
            var general = new GeneralSettingsStore(settings);
            general.Update(g => g.HideFromCapture = false);
            using var protection = new CaptureProtection(Dispatcher.CurrentDispatcher, general, NullLogger.Instance);
            protection.Start();

            var window = new Window { Title = "Liste", ShowActivated = false, Left = -2600, Top = -2600, Width = 300, Height = 200, ShowInTaskbar = true };
            window.Show();
            var hwnd = new WindowInteropHelper(window).Handle;
            var off = (Style: Style(hwnd), AltTab: InAltTab(hwnd));

            protection.Set(true, "test");
            var on = (Style: Style(hwnd), AltTab: InAltTab(hwnd), window.Left, window.Top);

            protection.Set(false, "test");
            protection.Settle(); // "off" right after "on" waits for quiet – apply it now
            var back = (Style: Style(hwnd), AltTab: InAltTab(hwnd), window.Left, window.Top);

            // A window that appears while protected is a tool window before anyone sees it.
            protection.Set(true, "test");
            var later = new Window { ShowActivated = false, Left = -2600, Top = -2600, Width = 100, Height = 100, ShowInTaskbar = true };
            later.Show();
            var laterStyle = Style(new WindowInteropHelper(later).Handle);
            protection.Set(false, "test");
            protection.Settle(); // "off" right after "on" waits for quiet – apply it now
            later.Close();
            window.Close();
            return (off, on, back, laterStyle, protection.IsAvailable);
        });

        Assert.True(result.IsAvailable);
        Assert.True(result.off.AltTab);
        Assert.Equal(0, result.off.Style & ToolWindow);
        Assert.Equal(ToolWindow, result.on.Style & ToolWindow);
        Assert.Equal(0, result.on.Style & AppWindow);
        Assert.False(result.on.AltTab);
        Assert.Equal((-2600d, -2600d), (result.on.Left, result.on.Top));
        Assert.Equal(result.off.Style, result.back.Style);
        Assert.True(result.back.AltTab);
        Assert.Equal((-2600d, -2600d), (result.back.Left, result.back.Top));
        Assert.Equal(ToolWindow, result.laterStyle & ToolWindow);
    }

    /// <summary>
    /// P4-1: a thread that rendered an image and never reads messages has a hidden WPF window. Changing its style would
    /// block the UI thread forever, so the switch must not even see it – but it still sees the hidden windows of its own thread.
    /// </summary>
    [Fact]
    public void Hidden_windows_of_other_threads_are_left_alone()
    {
        using var ready = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var foreign = IntPtr.Zero;
        var thread = new Thread(() =>
        {
            using var source = new HwndSource(new HwndSourceParameters("foreign") { WindowStyle = 0, Width = 10, Height = 10 });
            foreign = source.Handle;
            ready.Set();
            done.Wait(); // alive, but reads no messages
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var (own, all, visible) = Wpf.Run(() =>
            {
                using var source = new HwndSource(new HwndSourceParameters("own") { WindowStyle = 0, Width = 10, Height = 10 });
                var windows = new Win32ShieldWindows();
                return (source.Handle, windows.OwnTopLevelWindows(visibleOnly: false), windows.OwnTopLevelWindows(visibleOnly: true));
            });
            Assert.Contains(own, all);
            Assert.DoesNotContain(foreign, all);
            Assert.DoesNotContain(foreign, visible);
        }
        finally
        {
            done.Set();
            thread.Join();
        }
    }

    private static long Style(IntPtr hwnd) => GetWindowLongPtr(hwnd, -20).ToInt64();

    /// <summary>The rule Alt+Tab, the task view and the window pickers of OBS/Teams/Discord follow.</summary>
    private static bool InAltTab(IntPtr hwnd)
    {
        var style = Style(hwnd);
        return IsWindowVisible(hwnd) && (style & ToolWindow) == 0 && (GetWindow(hwnd, 4) == IntPtr.Zero || (style & AppWindow) != 0);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
}

internal static class Wait
{
    public static async Task<bool> UntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return condition();
    }
}
