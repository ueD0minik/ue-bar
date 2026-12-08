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

        // P3-3-Fix 1: a tile of one row is the small chat: a field and "Open chat" – sending opens the chat window.
        if (tile.Size.Rows < 2)
        {
            if (Content is not CompactChat)
            {
                _view = null;
                Content = new CompactChat(service, tile.Model.ModuleId, element);
            }

            return;
        }

        // P3-3-Fix 1: one chat per plugin chat – the tab and every big tile show the same conversation.
        var session = service.GetEmbedded(ChatTiles.Key(tile.Model.ModuleId, element.ActionId), tile.Model.ModuleId, element.ActionId);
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

    /// <summary>The key of the chat in tiles (P3-3-Fix 1): one per plugin and chat action, shared by the tab and every tile.</summary>
    public static string Key(string moduleId, string actionId) => $"{moduleId.ToLowerInvariant()}/{actionId}";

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

        if (service.ForgetIdleEmbedded(DateTimeOffset.UtcNow) > 0)
        {
            UeBar.App.Infrastructure.MemoryTrim.Soon("a forgotten chat"); // P3-3-Fix 2
        }
        if (service.EmbeddedWithContent == 0)
        {
            _timer?.Stop();
        }
    }

    public static void Stop() => _timer?.Stop();
}

/// <summary>
/// The small chat in a tile of one row (P3-3-Fix 1): a field and "Open chat". Enter or the send button opens the
/// plugin's chat window with the question (an open one gets it); the answer comes there. Nothing is kept here.
/// </summary>
internal sealed class CompactChat : Grid
{
    private readonly ContentActionService _service;
    private readonly string _moduleId;
    private readonly ChatElement _element;
    private readonly TextBox _input;
    private readonly TextBlock _placeholder;

    public CompactChat(ContentActionService service, string moduleId, ChatElement element)
    {
        _service = service;
        _moduleId = moduleId;
        _element = element;
        Margin = new Thickness(0, 2, 0, 0);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _input = new TextBox
        {
            Style = (Style)Application.Current.FindResource("EditTextBox"),
            Height = 30,
            Padding = new Thickness(8, 4, 8, 4),
            FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(_input, "CompactChatInput");
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Send();
            }
        };
        _placeholder = new TextBlock
        {
            Text = element.Placeholder ?? Localization.Loc.Get("Chat_Placeholder"),
            Style = (Style)Application.Current.FindResource("SubText"),
            IsHitTestVisible = false,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _input.TextChanged += (_, _) => _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Children.Add(_input);
        Children.Add(_placeholder);
        var send = Button("U+E724", Localization.Loc.Get("Response_Send"), Send);
        SetColumn(send, 1);
        Children.Add(send);
        var open = Button("U+E8A7", Localization.Loc.Get("Chat_OpenWindow"), () => Open(null));
        SetColumn(open, 2);
        Children.Add(open);
    }

    internal TextBox Input => _input;

    /// <summary>Sends the text: the chat window opens with it as the question.</summary>
    internal bool Send()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            return Open(null);
        }

        _input.Clear();
        return Open(text);
    }

    private bool Open(string? question)
    {
        // P3-3-Fix 2: never silently nothing – a line in the log, and a notice when the chat cannot open.
        var opened = _service.Run(null, _moduleId, _element.ActionId, ContentItem.Empty, new ContentActionStart
        {
            Origin = ContentOrigin.Chat,
            Question = question,
            AttachOnly = true,
        });
        ChatTiles.Log?.Info(_moduleId, $"Small chat tile: {(question is null ? "open chat" : $"question ({question.Length} chars)")} → {(opened ? "chat window" : "could not open")}");
        if (!opened)
        {
            ChatTiles.Host?.Toast(Localization.Loc.Get("Chat_TileFailed"));
        }

        return opened;
    }

    private static Button Button(string icon, string tip, Func<bool> click)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.FindResource("BarButton"),
            Width = 30,
            Height = 30,
            Margin = new Thickness(4, 0, 0, 0),
            Background = Brushes.Transparent,
            ToolTip = tip,
            Content = new TextBlock { Style = (Style)Application.Current.FindResource("IconText"), Text = Converters.IconGlyphs.Get(icon), FontSize = 13 },
        };
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }
}
