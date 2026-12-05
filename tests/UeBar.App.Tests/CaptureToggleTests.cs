// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UeBar.App.Capture;
using UeBar.App.Infrastructure;
using UeBar.App.Settings;
using UeBar.Core.Logging;
using UeBar.Core.Settings;
using Xunit.Abstractions;

namespace UeBar.App.Tests;

/// <summary>
/// P3-1-Fix 2: "hide from screen captures" switched while the window is being recorded (a running Windows.Graphics.Capture
/// session with the cursor, as OBS's window capture does it). Afterwards the window must still draw itself, answer the
/// mouse at once, and every switch must reach every window.
/// Category "LocalDesktop": a Windows.Graphics.Capture session needs a real desktop with a GPU – the GitHub runner refuses
/// it ("the parameter is incorrect"), so these run in the full local run, not in the CI.
/// </summary>
public sealed class CaptureToggleTests(ITestOutputHelper output)
{
    private PinActionAndIconTests.ListLog Log { get; } = new();

    private const int WmNcHitTest = 0x0084;
    private const int WmSetCursor = 0x0020;
    private const int WmMouseMove = 0x0200;

    [Fact]
    [Trait("Category", "LocalDesktop")]
    public void Switching_while_recorded_keeps_the_window_drawing_and_answering_the_mouse()
    {
        var setup = Wpf.Run(() =>
        {
            var settings = new SettingsService(Path.Combine(Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!, "toggle-" + Guid.NewGuid().ToString("N")[..8] + ".json"), null, NullLogger.Instance);
            settings.Load();
            var general = new GeneralSettingsStore(settings);
            general.Update(g => g.HideFromCapture = false);
            var protection = new CaptureProtection(Dispatcher.CurrentDispatcher, general, Log);
            protection.Start();
            var surface = new Border { Background = Brushes.DarkSlateBlue };
            var window = new Window
            {
                Title = "Einstellungen (Test)",
                Width = 520,
                Height = 360,
                Left = 40,
                Top = 40,
                ShowActivated = false,
                ShowInTaskbar = true,
                Content = surface,
            };
            window.SourceInitialized += (_, _) => SettingsUi.DarkChrome(window);
            window.Show();
            return (protection, window, surface, Hwnd: new WindowInteropHelper(window).Handle);
        });

        using var stop = new CancellationTokenSource();
        var frames = 0;
        var lastCenter = 0u;
        var recorder = new Thread(() => Safely(() => GraphicsCapture.Watch(setup.Hwnd, cursor: true, stop.Token, pixels =>
        {
            if (pixels is { } p)
            {
                Interlocked.Increment(ref frames);
                var offset = ((p.Height / 2) * p.Stride) + ((p.Width / 2) * 4);
                Volatile.Write(ref lastCenter, BitConverter.ToUInt32(p.Bgra, offset) & 0xFFFFFF);
            }

            return true;
        })))
        { IsBackground = true };
        recorder.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref frames) > 0, 5000), $"the recording runs ({_recorderError?.Message})"); // frames come when something changes
            var before = Measure(setup.Hwnd);
            var drawnBefore = Draws(setup.surface, Colors.OliveDrab, () => Volatile.Read(ref lastCenter));

            // Many switches, also right after each other – like the tray and the settings switch did it.
            var counts = Wpf.Run(() =>
            {
                var list = new List<(bool On, bool Hidden)>();
                for (var i = 0; i < 8; i++)
                {
                    setup.protection.Set(i % 2 == 0, "test");
                    list.Add((i % 2 == 0, setup.protection.IsHidden));
                }

                setup.protection.Settle();
                return list;
            });
            Assert.All(counts, c => Assert.Equal(c.On, c.Hidden));
            var switched = Log.Lines.Where(l => l.Contains("Hide from screen captures: o", StringComparison.Ordinal) && l.Contains(" windows", StringComparison.Ordinal)).ToList();
            var numbers = switched.Select(l => int.Parse(System.Text.RegularExpressions.Regex.Match(l, @"– (\d+) windows").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToList();
            output.WriteLine(string.Join(" | ", switched));
            Assert.True(numbers.Count == 1, "on and off reach the same windows: " + string.Join(", ", switched));

            var after = Measure(setup.Hwnd);
            var drawnAfter = Draws(setup.surface, Colors.Firebrick, () => Volatile.Read(ref lastCenter));
            output.WriteLine($"mouse messages before {before:0.00} ms, after {after:0.00} ms; drawn before {drawnBefore} ms, after {drawnAfter} ms; frames {frames}");

            Assert.True(drawnBefore >= 0, "the recording sees the window before switching");
            Assert.True(drawnAfter >= 0, "the window still draws itself after switching");
            Assert.True(after < Math.Max(5, before * 4), $"mouse messages answered quickly ({after:0.00} ms after, {before:0.00} ms before)");
        }
        finally
        {
            stop.Cancel();
            recorder.Join(3000);
            Wpf.Run(() =>
            {
                setup.protection.Set(false, "test");
                setup.protection.Settle();
                setup.protection.Dispose();
                setup.window.Close();
                return 0;
            });
        }
    }

    /// <summary>A recorder thread never ends the test process – its error becomes a test failure.</summary>
    private void Safely(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            _recorderError = ex;
        }
    }

    private Exception? _recorderError;

    /// <summary>Average time the window's thread needs for hit test, cursor and mouse move – what every mouse move sends.</summary>
    private static double Measure(IntPtr hwnd)
    {
        var center = (IntPtr)((60 << 16) | 60);
        var clock = Stopwatch.StartNew();
        const int rounds = 40;
        for (var i = 0; i < rounds; i++)
        {
            SendMessage(hwnd, WmNcHitTest, IntPtr.Zero, center);
            SendMessage(hwnd, WmSetCursor, hwnd, (IntPtr)((WmMouseMove << 16) | 1));
            SendMessage(hwnd, WmMouseMove, IntPtr.Zero, center);
        }

        return clock.Elapsed.TotalMilliseconds / rounds;
    }

    /// <summary>Paints the window in a colour and waits until the recording shows it: milliseconds, or -1 if it never does.</summary>
    private static long Draws(Border surface, Color color, Func<uint> center)
    {
        var wanted = (uint)((color.R << 16) | (color.G << 8) | color.B);
        Wpf.Run(() =>
        {
            surface.Background = new SolidColorBrush(color);
            return 0;
        });
        var clock = Stopwatch.StartNew();
        return SpinWait.SpinUntil(() => Near(center(), wanted), 3000) ? clock.ElapsedMilliseconds : -1;
    }

    private static bool Near(uint a, uint b) =>
        Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF)) < 12
        && Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)) < 12
        && Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) < 12;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [Fact]
    [Trait("Category", "LocalDesktop")]
    public void Quick_switching_that_ends_on_keeps_the_window_answering_and_drawing_while_a_recorder_keeps_retrying()
    {
        var setup = Wpf.Run(() =>
        {
            var settings = new SettingsService(Path.Combine(Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!, "toggle2-" + Guid.NewGuid().ToString("N")[..8] + ".json"), null, NullLogger.Instance);
            settings.Load();
            var general = new GeneralSettingsStore(settings);
            general.Update(g => g.HideFromCapture = false);
            var protection = new CaptureProtection(Dispatcher.CurrentDispatcher, general, NullLogger.Instance);
            protection.Start();
            var window = new Window { Title = "Einstellungen (Test)", Width = 520, Height = 360, Left = 40, Top = 40, ShowActivated = false, ShowInTaskbar = true, Content = new Border { Background = Brushes.DarkSlateBlue } };
            window.SourceInitialized += (_, _) => SettingsUi.DarkChrome(window);
            window.Show();
            return (protection, window, Hwnd: new WindowInteropHelper(window).Handle);
        });

        using var stop = new CancellationTokenSource();
        var sessions = 0;
        var recorder = new Thread(() => Safely(() =>
        {
            // Like a recorder that loses the window and grabs it again and again.
            while (!stop.IsCancellationRequested)
            {
                using var once = new CancellationTokenSource(150);
                GraphicsCapture.Watch(setup.Hwnd, cursor: true, once.Token, _ => true);
                Interlocked.Increment(ref sessions);
            }
        })) { IsBackground = true };
        recorder.Start();
        try
        {
            Thread.Sleep(500);
            Assert.True(_recorderError is null, $"the recorder runs: {_recorderError?.Message}");
            var before = Measure(setup.Hwnd);
            var renders = Wpf.Run(() =>
            {
                for (var i = 0; i < 7; i++)
                {
                    setup.protection.Set(i % 2 == 0, "test"); // ends on
                }

                return 0;
            });
            Thread.Sleep(800);
            var on = Measure(setup.Hwnd);
            var frames = RenderFrames(setup.window);
            output.WriteLine($"on at the end: mouse before {before:0.00} ms, while on {on:0.00} ms, render frames in 1 s {frames}, sessions {sessions}, style {GetWindowLongPtr(setup.Hwnd, -20):X}");
            Assert.True(on < Math.Max(5, before * 4), $"mouse messages answered quickly while on ({on:0.00} ms, {before:0.00} ms before)");
            Assert.True(frames > 30, $"the window keeps drawing ({frames} frames in a second)");
        }
        finally
        {
            stop.Cancel();
            recorder.Join(3000);
            Wpf.Run(() =>
            {
                setup.protection.Set(false, "test");
                setup.protection.Settle();
                setup.protection.Dispose();
                setup.window.Close();
                return 0;
            });
        }
    }

    /// <summary>How many frames WPF draws in one second while something on the window changes all the time.</summary>
    private static int RenderFrames(Window window)
    {
        var count = 0;
        var started = Stopwatch.StartNew();
        Wpf.Run(() =>
        {
            void OnRendering(object? s, EventArgs e)
            {
                count++;
                ((Border)window.Content).Background = new SolidColorBrush(Color.FromRgb((byte)(count * 7), 40, 90));
            }

            CompositionTarget.Rendering += OnRendering;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
            CompositionTarget.Rendering -= OnRendering;
            return 0;
        });
        return count;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    /// <summary>
    /// Manual reproduction only (<c>UEBAR_MANUAL_RECORD=1</c>, never in the CI): records the settings window of a running
    /// test instance for a minute with the cursor, like OBS's window capture, so the switch can be tried by hand.
    /// </summary>
    [Fact]
    [Trait("Category", "Manual")]
    public void Manual_record_the_settings_window_of_a_test_instance()
    {
        if (Environment.GetEnvironmentVariable("UEBAR_MANUAL_RECORD") != "1")
        {
            return;
        }

        var hwnd = IntPtr.Zero;
        EnumWindows((w, _) =>
        {
            var text = new System.Text.StringBuilder(256);
            GetWindowText(w, text, 256);
            if (text.ToString().EndsWith("Einstellungen", StringComparison.Ordinal) || text.ToString().EndsWith("Settings", StringComparison.Ordinal))
            {
                hwnd = w;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, hwnd);
        var frames = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("UEBAR_MANUAL_SECONDS"), out var s) ? s : 60));
        GraphicsCapture.Watch(hwnd, cursor: true, stop.Token, _ =>
        {
            frames++;
            return true;
        });
        output.WriteLine($"recorded {frames} frames");
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count);
}
