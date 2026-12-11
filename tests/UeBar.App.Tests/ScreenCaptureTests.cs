// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UeBar.App.Capture;
using UeBar.Bar;
using UeBar.Sdk;

namespace UeBar.App.Tests;

/// <summary>P3-5: screenshots of an assistant without the picking overlay – which monitor, which region, own windows left out.</summary>
public sealed class ScreenCaptureTests
{
    private static readonly IReadOnlyList<MonitorInfo> Monitors =
    [
        new("laptop", "Laptop", new PixelRect(0, 0, 1920, 1200), new PixelRect(0, 0, 1920, 1152), true, 1.5),
        new("oled", "LG OLED", new PixelRect(1920, -240, 5120, 1440), new PixelRect(1920, -240, 5120, 1392), false, 1.0),
    ];

    [Fact]
    public void A_monitor_by_number_from_the_left_or_by_part_of_its_name()
    {
        Assert.Equal("laptop", ScreenCaptureService.PickMonitor(new ScreenCaptureRequest(ScreenCaptureMode.Monitor) { MonitorNumber = 1 }, Monitors).Id);
        Assert.Equal("oled", ScreenCaptureService.PickMonitor(new ScreenCaptureRequest(ScreenCaptureMode.Monitor) { MonitorNumber = 2 }, Monitors).Id);
        Assert.Equal("oled", ScreenCaptureService.PickMonitor(new ScreenCaptureRequest(ScreenCaptureMode.Monitor) { MonitorName = "oled" }, Monitors).Id);

        var none = Assert.Throws<ArgumentException>(() => ScreenCaptureService.PickMonitor(new ScreenCaptureRequest(ScreenCaptureMode.Monitor) { MonitorNumber = 3 }, Monitors));
        Assert.Contains("there are 2", none.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => ScreenCaptureService.PickMonitor(new ScreenCaptureRequest(ScreenCaptureMode.Monitor) { MonitorName = "Beamer" }, Monitors));
    }

    [Fact]
    public void A_region_is_cut_to_the_screens_and_one_outside_is_refused()
    {
        var inside = ScreenCaptureService.Region(new ScreenCaptureRequest(ScreenCaptureMode.Region) { Region = new ScreenRect(100, 100, 300, 200) }, Monitors);
        Assert.Equal(new PixelRect(100, 100, 300, 200), inside);

        var over = ScreenCaptureService.Region(new ScreenCaptureRequest(ScreenCaptureMode.Region) { Region = new ScreenRect(-50, -300, 200, 400) }, Monitors);
        Assert.Equal(PixelRect.FromEdges(0, -240, 150, 100), over); // the desktop starts at 0, -240

        Assert.Throws<ArgumentException>(() => ScreenCaptureService.Region(new ScreenCaptureRequest(ScreenCaptureMode.Region) { Region = new ScreenRect(9000, 0, 10, 10) }, Monitors));
        Assert.Throws<ArgumentException>(() => ScreenCaptureService.Region(new ScreenCaptureRequest(ScreenCaptureMode.Region), Monitors));
        Assert.True(ScreenCaptureService.Intersect(new PixelRect(0, 0, 10, 10), new PixelRect(20, 20, 5, 5)).IsEmpty);
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public async Task Own_windows_are_never_on_the_picture_and_get_their_affinity_back()
    {
        // A magenta window of this process (= an own window of ue Bar) in front: a plain screen copy shows it, the
        // screenshot of the assistant does not – and afterwards the window can be captured again as before.
        var dispatcher = Wpf.Run(() => Dispatcher.CurrentDispatcher);
        var (window, handle, area) = Wpf.Run(() =>
        {
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true,
                ShowActivated = false,
                ShowInTaskbar = false,
                Background = new SolidColorBrush(Color.FromRgb(255, 0, 255)),
                Left = 120,
                Top = 120,
                Width = 160,
                Height = 160,
            };
            w.Show();
            var h = new WindowInteropHelper(w).Handle;
            GetWindowRect(h, out var r);
            return (w, h, PixelRect.FromEdges(r.Left, r.Top, r.Right, r.Bottom));
        });

        try
        {
            await Task.Delay(400);
            var probe = new PixelRect(area.X + (area.Width / 2) - 10, area.Y + (area.Height / 2) - 10, 20, 20);
            var plain = await Task.Run(() => Decode(ScreenGrab.Png(ScreenGrab.Capture(probe), new Int32Rect(0, 0, probe.Width, probe.Height))));
            Assert.True(IsMagenta(plain), "the test window is not on the screen – the check below would prove nothing");

            var service = new ScreenCaptureService(dispatcher, new PinActionAndIconTests.ListLog());
            var shot = await service.CaptureScreenAsync(new ScreenCaptureRequest(ScreenCaptureMode.Region) { Region = new ScreenRect(probe.X, probe.Y, probe.Width, probe.Height) }, default);

            Assert.False(IsMagenta(await Task.Run(() => Decode(shot.Image))), "an own window is on the assistant's screenshot");
            Assert.Equal(0u, Wpf.Run(() =>
            {
                GetWindowDisplayAffinity(handle, out var affinity);
                return affinity;
            }));
        }
        finally
        {
            Wpf.Run(() =>
            {
                window.Close();
                return 0;
            });
        }
    }

    private static (byte B, byte G, byte R) Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
        var at = ((bgra.PixelHeight / 2 * bgra.PixelWidth) + (bgra.PixelWidth / 2)) * 4;
        return (pixels[at], pixels[at + 1], pixels[at + 2]);
    }

    private static bool IsMagenta((byte B, byte G, byte R) p) => p.R > 230 && p.G < 30 && p.B > 230;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
}
