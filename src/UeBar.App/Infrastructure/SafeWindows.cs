// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Threading;

namespace UeBar.App.Infrastructure;

/// <summary>
/// P3-3-Fix 2: closing and showing windows without "Visibility cannot be set … while a Window is closing". WPF throws
/// when <see cref="Window.Close"/> or <see cref="Window.Show"/> reaches a window that is closing already – e.g. a
/// window that closes on a click and again in its own <see cref="Window.Deactivated"/>, which comes while it closes
/// (that was the image view of the chat). So: a window knows that it is closing, closing from an (de)activation event
/// goes later through the dispatcher, and a closing window is never closed or shown again.
/// </summary>
internal static class SafeWindows
{
    private static readonly DependencyProperty ClosingProperty =
        DependencyProperty.RegisterAttached("UeBarClosing", typeof(bool), typeof(SafeWindows), new PropertyMetadata(false));

    private static readonly DependencyProperty TrackedProperty =
        DependencyProperty.RegisterAttached("UeBarTracked", typeof(bool), typeof(SafeWindows), new PropertyMetadata(false));

    /// <summary>The window remembers from its <see cref="Window.Closing"/> on that it is going (once per window).</summary>
    public static T Track<T>(T window)
        where T : Window
    {
        if (!(bool)window.GetValue(TrackedProperty))
        {
            window.SetValue(TrackedProperty, true);
            window.Closing += (_, e) =>
            {
                if (!e.Cancel)
                {
                    window.SetValue(ClosingProperty, true);
                }
            };
            window.Closed += (_, _) => window.SetValue(ClosingProperty, true);
        }

        return window;
    }

    /// <summary>Closing or closed (tracked windows); an untracked window counts as gone once it was loaded and has no handle any more.</summary>
    public static bool IsClosing(Window window) =>
        (bool)window.GetValue(ClosingProperty)
        || (window.IsLoaded && PresentationSource.FromVisual(window) is null);

    /// <summary>Closes the window at once unless it is closing already.</summary>
    public static bool Close(Window? window)
    {
        if (window is null || IsClosing(window))
        {
            return false;
        }

        window.Close();
        return true;
    }

    /// <summary>Closes the window after the current event (use it in Activated/Deactivated and other window events).</summary>
    public static void CloseLater(Window? window)
    {
        window?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => Close(window));
    }

    /// <summary>Shows the window unless it is closing (a closing window cannot be shown again).</summary>
    public static bool Show(Window window)
    {
        if (IsClosing(window))
        {
            return false;
        }

        window.Show();
        return true;
    }
}
