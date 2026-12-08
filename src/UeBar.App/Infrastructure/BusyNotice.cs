// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static UeBar.App.Settings.SettingsUi;

namespace UeBar.App.Infrastructure;

/// <summary>
/// P3-3-Fix 2: a small "… is busy" window for work that runs in the background (e.g. adding a plugin). It appears only
/// if the work takes longer than <see cref="Delay"/>, never takes the focus, and the owner cannot be used meanwhile.
/// Disposing hides it (never inside an activation event – see <see cref="SafeClose"/>).
/// </summary>
internal sealed class BusyNotice : IDisposable
{
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    private readonly Window? _owner;
    private readonly DispatcherTimer _timer;
    private Window? _window;
    private bool _disposed;

    public BusyNotice(Window? owner, string text)
    {
        _owner = owner;
        if (owner is not null)
        {
            owner.IsEnabled = false;
        }

        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = Delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Show(text);
        };
        _timer.Start();
    }

    /// <summary>The window is shown (tests).</summary>
    public bool IsShown => _window is { IsVisible: true };

    private void Show(string text)
    {
        if (_disposed)
        {
            return;
        }

        var panel = (Color)Application.Current.FindResource("PanelColor");
        panel.A = 0xF6;
        var content = new StackPanel { Margin = new Thickness(22, 16, 22, 18) };
        content.Children.Add(new TextBlock { Text = text, FontSize = 14, Foreground = Res("TextBrush"), Margin = new Thickness(0, 0, 0, 10) });
        content.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Width = 240, Foreground = Res("AccentBrush"), Background = Res("ControlBrush"), BorderThickness = new Thickness(0) });
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = _owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = _owner is { IsVisible: true } ? _owner : null,
            FontFamily = (FontFamily)Application.Current.FindResource("BarFont"),
            Content = new Border
            {
                Background = new SolidColorBrush(panel),
                BorderBrush = Res("GripBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Child = content,
            },
        };
        WindowNames.Apply(_window, text);
        SafeWindows.Track(_window).Show();
    }

    /// <summary>Hides the notice for a moment (a question to the user in between).</summary>
    public void Pause()
    {
        _timer.Stop();
        SafeClose(_window);
        _window = null;
        if (_owner is not null)
        {
            _owner.IsEnabled = true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        SafeClose(_window);
        _window = null;
        if (_owner is not null)
        {
            _owner.IsEnabled = true;
        }
    }

    private static void SafeClose(Window? window) => SafeWindows.CloseLater(window);
}
