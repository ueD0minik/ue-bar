// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Bar;

/// <summary>
/// The name the windows of ue Bar show to other programs (P3-1-Fix 1, e.g. in the window list of OBS): only the window
/// titles. The program itself – exe, process, publisher, icon, tray, autostart – always stays "ue Bar", so it is always
/// clear what runs; the app never poses as another program.
/// </summary>
public static class WindowTitles
{
    public const string Default = "ue Bar";

    public const int MaxLength = 40;

    /// <summary>The name to use: trimmed, without control characters, at most <see cref="MaxLength"/>; empty = <see cref="Default"/>.</summary>
    public static string Normalize(string? custom)
    {
        if (string.IsNullOrWhiteSpace(custom))
        {
            return Default;
        }

        var clean = string.Join(' ', new string([.. custom.Where(c => !char.IsControl(c))]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > MaxLength)
        {
            clean = clean[..MaxLength].TrimEnd();
        }

        return clean.Length == 0 ? Default : clean;
    }

    /// <summary>"Name – part" (e.g. "Space Shuttle – Pin"), or the name alone.</summary>
    public static string Compose(string name, string? part) =>
        string.IsNullOrWhiteSpace(part) ? name : $"{name} – {part}";

    /// <summary>Tray tooltip: "ue Bar", or "Name (ue Bar)" with an own name – the program is always named.</summary>
    public static string Tray(string name) =>
        string.Equals(name, Default, StringComparison.Ordinal) ? Default : $"{name} ({Default})";
}
