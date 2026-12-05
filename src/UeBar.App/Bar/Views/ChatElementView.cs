// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UeBar.App.Bar.ViewModels;
using UeBar.App.ContentActions;
using UeBar.Core.Logging;
using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.App.Bar.Views;

/// <summary>
/// Building block "chat" in a tile (P3-3, <see cref="ChatElement"/>): the same <see cref="ChatView"/> as the chat
/// window. The conversation belongs to the core (<see cref="ContentActionService.GetEmbedded"/>, one per tile) – it
/// stays while the bar is closed or the tile is drawn again, nothing is drawn meanwhile, and it is forgotten after the
/// provider's idle time (<see cref="ChatTiles"/>). While the chat has the keyboard the bar stays open, like the Assist
/// field.
/// </summary>
internal sealed class ChatElementView : UserControl
{
    private ChatView? _view;
    private bool _holding;

    public ChatElementView()
    {
        Focusable = false;
        Cursor = Cursors.Arrow; // the tile shows a hand – not inside the chat
        Loaded += (_, _) => Build();
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded)
            {
                Build();
            }
        };
        PreviewMouseDown += (_, _) => BeginInput();
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                // A menu of the chat (attach) has the keyboard for a moment – that is still the chat.
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (!IsKeyboardFocusWithin && !InPopup(Keyboard.FocusedElement as DependencyObject))
                    {
                        EndInput();
                    }
                });
            }
        };
        Unloaded += (_, _) =>
        {
            EndInput();
            if (_view is not null)
            {
                _view.Session.Changed -= OnSessionChanged;
            }
        };
    }

    private void Build()
    {
        if (DataContext is not ChatElement element || FindTile() is not { } tile || ChatTiles.Service is not { } service || ChatTiles.Host is not { } host)
        {
            Content = null;
            return;
        }

        var session = service.GetEmbedded(tile.Model.TileId, tile.Model.ModuleId, element.ActionId);
        if (session is null)
        {
            Content = new TextBlock { Text = Localization.Loc.Get("Response_ModuleGone"), Style = (Style)FindResource("SubText"), Margin = new Thickness(6) };
            return;
        }

        if (_view?.Session == session)
        {
            return;
        }

        if (_view is not null)
        {
            _view.Session.Changed -= OnSessionChanged;
        }

        _view = new ChatView(session, host, windowChrome: false, element.Placeholder);
        session.Changed += OnSessionChanged;
        Content = _view;
    }

    /// <summary>A chat with something in it is checked for idleness once a minute (and only then).</summary>
    private void OnSessionChanged(object? sender, EventArgs e) => ChatTiles.WatchIdle();

    private TileViewModel? FindTile()
    {
        DependencyObject? current = this;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: TileViewModel tile })
            {
                return tile;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void BeginInput()
    {
        if (_holding || FindPanel() is not { } panel)
        {
            return;
        }

        _holding = true;
        panel.RequestInput();
    }

    private void EndInput()
    {
        if (!_holding)
        {
            return;
        }

        _holding = false;
        FindPanel()?.EndInput();
    }

    private static bool InPopup(DependencyObject? element)
    {
        for (var current = element; current is not null; current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current.GetType().Name == "PopupRoot")
            {
                return true;
            }
        }

        return false;
    }

    private PanelView? FindPanel()
    {
        DependencyObject? current = this;
        while (current is not null and not PanelView)
        {
            current = VisualTreeHelper.GetParent(current);
        }

        return current as PanelView;
    }
}

/// <summary>
/// P3-3: what chats in tiles need from the app, and the idle check: a background timer once a minute, running only
/// while a chat in a tile has something to forget.
/// </summary>
internal static class ChatTiles
{
    private static DispatcherTimer? _timer;

    public static ContentActionService? Service { get; set; }

    public static IChatHost? Host { get; set; }

    public static IUeLogger? Log { get; set; }

    public static void WatchIdle()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || Service is null)
        {
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            if (_timer is null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
                _timer.Tick += (_, _) => Check();
            }

            if (!_timer.IsEnabled && Service?.EmbeddedWithContent > 0)
            {
                _timer.Start();
            }
        });
    }

    internal static void Check()
    {
        if (Service is not { } service)
        {
            _timer?.Stop();
            return;
        }

        service.ForgetIdleEmbedded(DateTimeOffset.UtcNow);
        if (service.EmbeddedWithContent == 0)
        {
            _timer?.Stop();
        }
    }

    public static void Stop() => _timer?.Stop();
}
