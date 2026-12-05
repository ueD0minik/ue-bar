// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Bar;

/// <summary>Where the chat window was (section "chatWindow" in settings.json – per device, P3-3). In DIP.</summary>
public sealed class ChatWindowSettings
{
    public const string SectionName = "chatWindow";

    public double? Left { get; set; }

    public double? Top { get; set; }

    public double? Width { get; set; }

    public double? Height { get; set; }
}

/// <summary>A rectangle in DIP.</summary>
public readonly record struct DipRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;
}

/// <summary>P3-3: the chat window comes back where it was – if that place is still on a screen.</summary>
public static class ChatPlacement
{
    public const double DefaultWidth = 600;
    public const double DefaultHeight = 560;
    public const double MinWidth = 380;
    public const double MinHeight = 300;

    /// <summary>This much of the top of the window (where it is dragged) must be on a screen.</summary>
    private const double VisibleWidth = 120;
    private const double VisibleHeight = 40;

    /// <summary>
    /// The saved place, made to fit: size at least the minimum and at most the work area it is on; null when nothing
    /// is saved or the top of the window would be on no screen (a monitor gone) – then the window opens near the mouse.
    /// </summary>
    public static DipRect? Restore(ChatWindowSettings? saved, IReadOnlyList<DipRect> workAreas)
    {
        if (saved is not { Left: { } left, Top: { } top, Width: { } width, Height: { } height } || workAreas.Count == 0
            || !double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height))
        {
            return null;
        }

        foreach (var area in workAreas)
        {
            var visibleX = Math.Min(left + width, area.Right) - Math.Max(left, area.X);
            var visibleY = Math.Min(top + VisibleHeight, area.Bottom) - Math.Max(top, area.Y);
            if (visibleX >= Math.Min(VisibleWidth, width) && visibleY >= VisibleHeight - 0.5 && top >= area.Y - 0.5)
            {
                var w = Math.Clamp(width, MinWidth, Math.Max(MinWidth, area.Width));
                var h = Math.Clamp(height, MinHeight, Math.Max(MinHeight, area.Height));
                var x = Math.Clamp(left, area.X - w + VisibleWidth, area.Right - VisibleWidth);
                var y = Math.Clamp(top, area.Y, Math.Max(area.Y, area.Bottom - VisibleHeight));
                return new DipRect(x, y, w, h);
            }
        }

        return null;
    }

    public static ChatWindowSettings Save(DipRect bounds) => new()
    {
        Left = Math.Round(bounds.X, 1),
        Top = Math.Round(bounds.Y, 1),
        Width = Math.Round(bounds.Width, 1),
        Height = Math.Round(bounds.Height, 1),
    };
}
