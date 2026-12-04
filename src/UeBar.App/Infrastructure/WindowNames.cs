// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using UeBar.Bar;

namespace UeBar.App.Infrastructure;

/// <summary>
/// The titles of every window of the app (P3-1-Fix 1): "Name" or "Name – part" with the name from the settings
/// (default "ue Bar"). One place: each window says its part once (<see cref="Apply"/>); windows that say nothing get the
/// name when they load. Changing the name updates every open window at once. Only titles – nothing else is renamed.
/// </summary>
internal static class WindowNames
{
    private static readonly DependencyProperty PartProperty =
        DependencyProperty.RegisterAttached("TitlePart", typeof(string), typeof(WindowNames), new PropertyMetadata(null));

    private static bool _registered;

    /// <summary>The name right now.</summary>
    public static string Name { get; private set; } = WindowTitles.Default;

    public static event EventHandler? Changed;

    /// <summary>Gives every window that does not set its own part the name as it loads (once, at start).</summary>
    public static void Register()
    {
        if (_registered)
        {
            return;
        }

        _registered = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is Window window && window.ReadLocalValue(PartProperty) == DependencyProperty.UnsetValue)
            {
                Apply(window, null);
            }
        }), handledEventsToo: true);
    }

    /// <summary>The title of <paramref name="window"/>: the name, with <paramref name="part"/> after a dash.</summary>
    public static void Apply(Window window, string? part)
    {
        window.SetValue(PartProperty, part ?? "");
        window.Title = WindowTitles.Compose(Name, part);
    }

    /// <summary>A new name (from the settings): every open window follows at once.</summary>
    public static void Set(string? custom)
    {
        var name = WindowTitles.Normalize(custom);
        if (string.Equals(name, Name, StringComparison.Ordinal))
        {
            return;
        }

        Name = name;
        if (Application.Current is { } app)
        {
            foreach (var window in app.Windows.OfType<Window>())
            {
                var part = window.GetValue(PartProperty) as string;
                window.Title = WindowTitles.Compose(Name, part);
            }
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }
}
