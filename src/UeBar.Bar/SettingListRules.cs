// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using UeBar.Sdk;

namespace UeBar.Bar;

/// <summary>
/// List fields of plugin settings (P3-3-Fix 1): entries can be reordered, and the entries of the field's default list
/// (matched by "id") are the plugin's standard entries – they can be reset instead of removed, and one that a stored
/// list does not have yet (new in a later version of the plugin) is added at the end.
/// </summary>
public static class SettingListRules
{
    /// <summary>Data format of an entry being dragged within a list.</summary>
    public const string DragFormat = "UeBarSettingListEntry";

    /// <summary>The standard entries by "id" (copies); empty without a default list.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Defaults(string? defaultValue)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var entry in ModuleSettingValues.ParseList(defaultValue))
        {
            if (entry.TryGetValue("id", out var id) && id.Length > 0)
            {
                result.TryAdd(id, new Dictionary<string, string>(entry, StringComparer.Ordinal));
            }
        }

        return result;
    }

    /// <summary>The entries plus every standard entry they do not have, at the end, in the order of the default list.</summary>
    public static IReadOnlyList<Dictionary<string, string>> WithMissingDefaults(
        IReadOnlyList<Dictionary<string, string>> items,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> defaults)
    {
        var result = items.ToList();
        var present = items.Select(i => i.TryGetValue("id", out var id) ? id : null).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
        foreach (var (id, entry) in defaults)
        {
            if (!present.Contains(id))
            {
                result.Add(new Dictionary<string, string>(entry, StringComparer.Ordinal));
            }
        }

        return result;
    }

    /// <summary>Moves the entry at <paramref name="from"/> to <paramref name="to"/> (clamped). False when nothing moved.</summary>
    public static bool Move<T>(IList<T> items, int from, int to)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (from < 0 || from >= items.Count)
        {
            return false;
        }

        to = Math.Clamp(to, 0, items.Count - 1);
        if (to == from)
        {
            return false;
        }

        var item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
        return true;
    }
}
