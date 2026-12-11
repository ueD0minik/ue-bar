// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Threading;
using UeBar.App.Infrastructure;
using UeBar.App.Interop;
using UeBar.Bar;
using UeBar.Core.Logging;
using UeBar.Sdk;

namespace UeBar.App.Capture;

/// <summary>
/// Screenshots without the picking overlay (P3-5, <see cref="IScreenCapture"/>) – for tools of an assistant. ue Bar's
/// own windows are never on the picture: a whole monitor or a region is copied while every visible window of the process
/// has the display affinity "exclude from capture" (only for that moment, then the old value comes back); a window is
/// taken with its own picture (Windows.Graphics.Capture, PrintWindow), so the chat in front of it does not matter.
/// </summary>
internal sealed class ScreenCaptureService(Dispatcher dispatcher, IUeLogger log) : IScreenCapture
{
    private readonly SemaphoreSlim _one = new(1, 1);

    public async Task<ScreenCaptureResult> CaptureScreenAsync(ScreenCaptureRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var monitors = MonitorService.GetMonitors().OrderBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).ToList();
            if (monitors.Count == 0)
            {
                throw new InvalidOperationException("No monitor found");
            }

            var sdkMonitors = monitors.Select(ToSdk).ToList();
            return request.Mode switch
            {
                ScreenCaptureMode.ActiveWindow or ScreenCaptureMode.Window => await CaptureWindowAsync(request, monitors, sdkMonitors, cancellationToken).ConfigureAwait(false),
                ScreenCaptureMode.Region => await CaptureAreaAsync(Region(request, monitors), null, monitors, sdkMonitors, cancellationToken).ConfigureAwait(false),
                _ => await CaptureAreaAsync(PickMonitor(request, monitors).Bounds, null, monitors, sdkMonitors, cancellationToken).ConfigureAwait(false),
            };
        }
        finally
        {
            _one.Release();
        }
    }

    // ------------------------------------------------------------------ choosing

    /// <summary>By number (1 = leftmost), by part of the name, or the monitor with the mouse.</summary>
    internal static MonitorInfo PickMonitor(ScreenCaptureRequest request, IReadOnlyList<MonitorInfo> monitors)
    {
        if (request.MonitorNumber is { } number)
        {
            return number >= 1 && number <= monitors.Count
                ? monitors[number - 1]
                : throw new ArgumentException($"There is no monitor {number}; there are {monitors.Count} (1 = the leftmost).");
        }

        if (!string.IsNullOrWhiteSpace(request.MonitorName))
        {
            return monitors.FirstOrDefault(m => m.Name.Contains(request.MonitorName.Trim(), StringComparison.OrdinalIgnoreCase)
                    || m.Id.Contains(request.MonitorName.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"No monitor with this name; there are {monitors.Count} (use the number 1 to {monitors.Count}).");
        }

        var cursor = MonitorService.CursorPosition();
        return cursor is { } p ? monitors.FirstOrDefault(m => m.Bounds.Contains(p)) ?? monitors.First(m => m.IsPrimary) : monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    internal static PixelRect Region(ScreenCaptureRequest request, IReadOnlyList<MonitorInfo> monitors)
    {
        if (request.Region is not { Width: > 0, Height: > 0 } r)
        {
            throw new ArgumentException("A region needs a width and a height.");
        }

        var desktop = ScreenSelection.VirtualBounds(monitors);
        var x = Math.Max(r.X, desktop.X);
        var y = Math.Max(r.Y, desktop.Y);
        var right = Math.Min(r.X + r.Width, desktop.Right);
        var bottom = Math.Min(r.Y + r.Height, desktop.Bottom);
        return right > x && bottom > y
            ? PixelRect.FromEdges(x, y, right, bottom)
            : throw new ArgumentException($"The region is outside the screens (the desktop is {desktop.Width}×{desktop.Height} from {desktop.X},{desktop.Y}).");
    }

    // ------------------------------------------------------------------ capturing

    private async Task<ScreenCaptureResult> CaptureAreaAsync(PixelRect area, string? title, IReadOnlyList<MonitorInfo> monitors, IReadOnlyList<ScreenMonitor> sdkMonitors, CancellationToken cancellationToken)
    {
        var changed = await dispatcher.InvokeAsync(HideOwnWindows);
        try
        {
            if (changed.Count > 0)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false); // the compositor takes the new affinity with the next frame
            }

            PinInterop.DwmFlush();
            var started = Environment.TickCount64;
            var picture = ScreenGrab.Capture(area);
            var png = ScreenGrab.Png(picture, new Int32Rect(0, 0, area.Width, area.Height));
            log.Info(null, $"Screen capture without picking: {area.Width}×{area.Height} in {Environment.TickCount64 - started} ms ({changed.Count} own window(s) left out)");
            return Result(png, area, title, monitors, sdkMonitors);
        }
        finally
        {
            if (changed.Count > 0)
            {
                await dispatcher.InvokeAsync(() => Restore(changed));
            }
        }
    }

    private async Task<ScreenCaptureResult> CaptureWindowAsync(ScreenCaptureRequest request, IReadOnlyList<MonitorInfo> monitors, IReadOnlyList<ScreenMonitor> sdkMonitors, CancellationToken cancellationToken)
    {
        var shield = new Win32ShieldWindows();
        var own = shield.OwnTopLevelWindows(visibleOnly: false);
        var windows = WindowFinder.Snapshot(own);
        ScreenWindow window;
        if (request.Mode == ScreenCaptureMode.ActiveWindow)
        {
            // The window in front – unless it is ours (the chat the user typed in): then the topmost other window.
            var foreground = Win32.GetForegroundWindow();
            window = windows.FirstOrDefault(w => w.Handle == foreground) ?? windows.FirstOrDefault()
                ?? throw new ArgumentException("There is no open window.");
        }
        else
        {
            var part = request.WindowTitle?.Trim();
            window = string.IsNullOrEmpty(part)
                ? throw new ArgumentException("Give a part of the window title.")
                : windows.FirstOrDefault(w => w.Title.Contains(part, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException("No open window has this in its title. Open windows: "
                        + string.Join("; ", windows.Where(w => w.Title.Length > 0).Take(15).Select(w => w.Title.Length > 60 ? w.Title[..60] : w.Title)));
        }

        var monitor = Largest(window.Bounds, monitors) ?? monitors[0];
        var shot = await Task.Run(() => WindowCapture.Capture(window.Handle, monitor.Scale, monitor.Bounds, message => log.Info(null, message)), cancellationToken).ConfigureAwait(false);
        if (shot is { } s)
        {
            log.Info(null, $"Window capture without picking: {s.Image.Width}×{s.Image.Height} ({s.Method})");
            return Result(ScreenGrab.Png(s.Image), s.Bounds, window.Title, monitors, sdkMonitors);
        }

        // The window gives no picture of its own: what is on the screen there (ue Bar's windows left out).
        var visible = Intersect(window.Bounds, monitor.Bounds);
        return await CaptureAreaAsync(visible.IsEmpty ? window.Bounds : visible, window.Title, monitors, sdkMonitors, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>UI thread: every visible window of ue Bar gets "exclude from capture"; returns the old values.</summary>
    private List<(IntPtr Window, uint Affinity)> HideOwnWindows()
    {
        var shield = new Win32ShieldWindows();
        var changed = new List<(IntPtr, uint)>();
        foreach (var window in shield.OwnTopLevelWindows(visibleOnly: true))
        {
            var old = shield.GetAffinity(window);
            if (old == CaptureShieldSupport.AffinityExcludeFromCapture)
            {
                continue;
            }

            if (shield.SetAffinity(window, CaptureShieldSupport.AffinityExcludeFromCapture))
            {
                changed.Add((window, old));
            }
            else
            {
                log.Warn(null, $"Screen capture: an own window could not be left out (error {shield.LastError})");
            }
        }

        return changed;
    }

    private static void Restore(List<(IntPtr Window, uint Affinity)> changed)
    {
        var shield = new Win32ShieldWindows();
        foreach (var (window, affinity) in changed)
        {
            // "Hide from captures" may have been switched meanwhile – its value wins.
            shield.SetAffinity(window, CaptureProtection.Current?.ExpectedAffinity ?? affinity);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static ScreenCaptureResult Result(byte[] png, PixelRect bounds, string? title, IReadOnlyList<MonitorInfo> monitors, IReadOnlyList<ScreenMonitor> sdkMonitors)
    {
        var monitor = Largest(bounds, monitors);
        return new ScreenCaptureResult(png, new ScreenRect(bounds.X, bounds.Y, bounds.Width, bounds.Height))
        {
            WindowTitle = title,
            Monitor = monitor is null ? null : ToSdk(monitor),
            Monitors = sdkMonitors,
        };
    }

    private static MonitorInfo? Largest(PixelRect area, IReadOnlyList<MonitorInfo> monitors) =>
        monitors.Select(m => (Monitor: m, Part: Intersect(m.Bounds, area))).Where(x => !x.Part.IsEmpty)
            .OrderByDescending(x => (long)x.Part.Width * x.Part.Height).Select(x => x.Monitor).FirstOrDefault();

    internal static PixelRect Intersect(PixelRect a, PixelRect b)
    {
        var x = Math.Max(a.X, b.X);
        var y = Math.Max(a.Y, b.Y);
        var right = Math.Min(a.Right, b.Right);
        var bottom = Math.Min(a.Bottom, b.Bottom);
        return right > x && bottom > y ? PixelRect.FromEdges(x, y, right, bottom) : default;
    }

    private static ScreenMonitor ToSdk(MonitorInfo m) =>
        new(m.Name, new ScreenRect(m.Bounds.X, m.Bounds.Y, m.Bounds.Width, m.Bounds.Height), new ScreenRect(m.WorkArea.X, m.WorkArea.Y, m.WorkArea.Width, m.WorkArea.Height), m.Scale, m.IsPrimary);
}
