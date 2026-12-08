// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UeBar.App.Localization;
using UeBar.Bar;
using UeBar.Core.Modules;
using static UeBar.App.Settings.SettingsUi;

namespace UeBar.App.ContentActions;

/// <summary>
/// The chat window (P3-3, before: the answer window of P3-1): the core's <see cref="ChatView"/> in the bar design –
/// borderless, round corners, movable, resizable; place and size are remembered per device. A chat action has one
/// window (Win+Alt+C brings it to the front); other actions open one each. Everything lives in memory: closing,
/// "New chat" and the idle time of the provider forget the conversation. Hidden from screen captures like every
/// window of the app (P2-7).
/// </summary>
internal sealed class ChatWindow : Window
{
    private readonly ContentActionSession _session;
    private readonly ContentActionUi _ui;
    private readonly DispatcherTimer _idle;
    private readonly ChatView _view;

    public ChatWindow(ContentActionSession session, ContentActionUi ui)
    {
        _session = session;
        _ui = ui;
        _view = new ChatView(session, ui, windowChrome: true);
        UeBar.App.Infrastructure.WindowNames.Apply(this, _view.Heading);
        Width = ChatPlacement.DefaultWidth;
        Height = ChatPlacement.DefaultHeight;
        MinWidth = ChatPlacement.MinWidth;
        MinHeight = ChatPlacement.MinHeight;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = true;
        Topmost = true;
        Icon = UeBar.App.Settings.AppIcon.ImageSource;
        FontFamily = (FontFamily)Application.Current.FindResource("BarFont");
        Foreground = Res("TextBrush");
        UseLayoutRounding = true;

        var panel = (Color)Application.Current.FindResource("PanelColor");
        panel.A = 0xFA;
        Content = new System.Windows.Controls.Border
        {
            Background = new SolidColorBrush(panel),
            BorderBrush = Res("GripBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22),
            Child = _view,
        };

        UeBar.App.Infrastructure.SafeWindows.Track(this);
        _view.CloseRequested += (_, _) => UeBar.App.Infrastructure.SafeWindows.Close(this);
        _view.PasteRequested += (_, text) => _ = PasteAsync(text);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled)
            {
                e.Handled = true;
                if (_session.IsRunning)
                {
                    _session.Cancel();
                }
                else
                {
                    UeBar.App.Infrastructure.SafeWindows.Close(this);
                }
            }
        };

        _idle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        _idle.Tick += (_, _) => CheckIdle();
        Loaded += (_, _) =>
        {
            _idle.Start();
            if (ShowActivated)
            {
                Activate();
                _view.FocusInput();
            }
        };
        Closing += (_, _) => _ui.RememberPlacement(this);
        Closed += (_, _) =>
        {
            _idle.Stop();
            _session.Dispose();
            _ui.Closed(this);
            UeBar.App.Infrastructure.MemoryTrim.Soon("a chat window"); // P3-3-Fix 2: its pictures and answers go back to Windows
        };
    }

    public ContentActionSession Session => _session;

    internal ChatView View => _view;

    /// <summary>Brought to the front again (Win+Alt+C with an open chat).</summary>
    public void BringToFront()
    {
        if (UeBar.App.Infrastructure.SafeWindows.IsClosing(this))
        {
            return; // closing right now – a new one opens next time
        }

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        _view.FocusInput();
    }

    /// <summary>Puts the window on the monitor under the mouse, a bit above the middle.</summary>
    public void PlaceNearMouse()
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        var area = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
        Left = (area.Left / scale) + ((area.Width / scale) - Width) / 2;
        Top = (area.Top / scale) + Math.Max(24, ((area.Height / scale) - Height) / 3);
    }

    private async Task PasteAsync(string text)
    {
        if (text.Length == 0 || _session.PasteTarget is not { } target)
        {
            return;
        }

        // The window goes out of the way first, so the target gets the focus back.
        Hide();
        var ok = await _ui.PasteAsync(text, target);
        if (UeBar.App.Infrastructure.SafeWindows.IsClosing(this))
        {
            return; // closed meanwhile (idle time, exit) – nothing to show again
        }

        if (ok && !_session.IsChat)
        {
            UeBar.App.Infrastructure.SafeWindows.Close(this);
            return;
        }

        // A chat stays: it comes back without taking the focus from the window the text went to.
        ShowActivated = !ok;
        Show();
        ShowActivated = true;
        if (!ok)
        {
            _ui.Toast(Loc.Get("Response_PasteFailed"));
        }
    }

    private void CheckIdle()
    {
        if (_session.IsIdle(DateTimeOffset.UtcNow))
        {
            UeBar.App.Infrastructure.SafeWindows.Close(this);
        }
    }
}
