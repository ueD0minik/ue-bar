// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UeBar.App.Bar.Converters;
using UeBar.App.Localization;
using UeBar.Bar;
using UeBar.Core.Modules;
using UeBar.Sdk;
using static UeBar.App.Settings.SettingsUi;

namespace UeBar.App.ContentActions;

/// <summary>What the chat needs from the app (copy, paste, pin, pick a screen area, show an image).</summary>
internal interface IChatHost
{
    Task<bool> CopyAsync(string text);

    bool Pin(string text, string title);

    void Toast(string text);

    /// <summary>Lets the user pick a screen area (the window <paramref name="hide"/> goes out of the way); the area as PNG or null.</summary>
    Task<byte[]?> PickScreenAreaAsync(Window? hide);

    /// <summary>Shows the image big.</summary>
    void ShowImage(byte[] png, Window? owner);
}

/// <summary>
/// The chat (P3-3) – one building block for the chat window and the chat tab (<see cref="ChatElement"/>): the history
/// (Markdown answers, images as small pictures – a click shows them big), an input field that grows up to eight lines
/// (Enter sends, Shift+Enter is a new line, Ctrl+V takes text with all its paragraphs or an image), images by Ctrl+V,
/// drag and drop or "Attach image" (file or screen area), each removable with ✕ before sending, quick actions of the
/// same plugin for what was attached last, and Copy / Pin / Paste for every answer. Draws nothing while it is not
/// visible (a closed bar); everything lives in the <see cref="ContentActionSession"/>, i.e. in memory.
/// </summary>
internal sealed class ChatView : UserControl
{
    private readonly ContentActionSession _session;
    private readonly IChatHost _host;
    private readonly bool _windowChrome;
    private readonly StackPanel _history = new();
    private readonly StackPanel _current = new();
    private readonly ScrollViewer _scroller;
    private readonly RichTextBox _answer = MarkdownView.Create();
    private readonly Border _answerCard;
    private readonly StackPanel _currentUser = new();
    private readonly TextBlock _status;
    private readonly TextBlock _error;
    private readonly TextBlock _emptyHint;
    private readonly StackPanel _answerButtons;
    private readonly Button _stop;
    private readonly WrapPanel _quickActions = new() { Margin = new Thickness(14, 0, 14, 4) };
    private readonly WrapPanel _attachments = new() { Margin = new Thickness(14, 0, 14, 4) };
    private readonly Button _pictureHint;
    private IReadOnlyList<PreparedImage> _hintPictures = [];
    private DispatcherTimer? _hintTimer;
    private readonly ComboBox _options;

    /// <summary>P4-1: "Role: none ▾" – shown when a plugin offers roles.</summary>
    private readonly Button _role;
    private readonly TextBlock _roleText;
    private readonly TextBox _input;
    private readonly TextBlock _placeholder;
    private readonly StackPanel _toolSteps = new();
    /// <summary>Tool steps of the running answer (P3-4) – between the question and the answer.</summary>
    private readonly StackPanel _currentSteps = new();
    /// <summary>Steps where "Always allow" is ticked – survives redrawing the cards.</summary>
    private readonly HashSet<string> _alwaysTicked = new(StringComparer.Ordinal);
    private bool _renderPending;
    private bool _wasRunning;
    private bool _dirty = true;
    private bool _updatingOptions;
    private int _shownTurns = -1;
    private int _shownSteps = -1;
    private string _shownAnswer = "";
    private string _quickKey = "";
    private string _attachKey = "";

    public ChatView(ContentActionSession session, IChatHost host, bool windowChrome, string? placeholder = null)
    {
        _session = session;
        _host = host;
        _windowChrome = windowChrome;
        Placeholder = placeholder;
        Foreground = Res("TextBrush");
        AllowDrop = true;
        Focusable = false;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // history
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // quick actions
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // attachments
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // input

        // Header: (window) icon and title – drag to move; switcher, new chat, (window) close.
        var header = new Grid { Margin = windowChrome ? new Thickness(18, 12, 10, 6) : new Thickness(4, 0, 0, 4), Background = Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (windowChrome)
        {
            header.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not ComboBox && Window.GetWindow(this) is { } window)
                {
                    window.DragMove();
                }
            };
            header.Children.Add(new TextBlock
            {
                Style = StyleOf("IconText"),
                Text = IconGlyphs.Get(session.Action.Action.Icon ?? "U+E8BD"),
                FontSize = 16,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Res("AccentBrush"),
            });
            var title = new TextBlock
            {
                Text = Heading,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
        }

        _options = new ComboBox
        {
            Style = StyleOf("DarkComboBox"),
            MinWidth = 130,
            Height = 30,
            Margin = new Thickness(8, 0, 4, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = Loc.Get("Response_OptionTip"),
        };
        _options.SelectionChanged += (_, _) => OnOptionChosen();
        _roleText = new TextBlock { FontSize = 13, MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var roleContent = new StackPanel { Orientation = Orientation.Horizontal };
        roleContent.Children.Add(_roleText);
        roleContent.Children.Add(new TextBlock { Style = StyleOf("IconText"), Text = IconGlyphs.Get("U+E70D"), FontSize = 10, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        _role = new Button
        {
            Style = StyleOf("BarButton"),
            Height = 30,
            Padding = new Thickness(12, 0, 10, 0),
            Margin = new Thickness(8, 0, 0, 0),
            Content = roleContent,
            ToolTip = Loc.Get("Chat_RoleTip"),
            Visibility = Visibility.Collapsed,
        };
        _role.Click += (_, _) => _ = OpenRoleMenuAsync();
        System.Windows.Automation.AutomationProperties.SetAutomationId(_role, "ChatRole");
        Grid.SetColumn(_role, 2);
        header.Children.Add(_role);
        Grid.SetColumn(_options, 3);
        header.Children.Add(_options);

        var newChat = IconButton(IconGlyphs.Get("U+E710"), Loc.Get("Response_NewChat"), NewChat);
        Grid.SetColumn(newChat, 4);
        header.Children.Add(newChat);
        if (windowChrome)
        {
            var close = IconButton(IconGlyphs.Get("U+E711"), Loc.Get("Response_Close"), () => CloseRequested?.Invoke(this, EventArgs.Empty));
            Grid.SetColumn(close, 5);
            header.Children.Add(close);
        }

        // A long role name gives way: switcher and "new chat" stay visible in a narrow tile.
        void FitRole()
        {
            const double RoleFrame = 48; // padding, arrow and margin around the name
            var others = header.Children.OfType<FrameworkElement>().Where(e => e != _role && Grid.GetColumn(e) != 1 && e.Visibility == Visibility.Visible)
                .Sum(e => e.ActualWidth + e.Margin.Left + e.Margin.Right);
            _roleText.MaxWidth = Math.Clamp(ActualWidth - header.Margin.Left - header.Margin.Right - others - RoleFrame - (windowChrome ? 90 : 0), 60, 210);
        }

        SizeChanged += (_, _) => FitRole(); // not the header: it grows with a content that is too wide
        _options.SizeChanged += (_, _) => FitRole();
        root.Children.Add(header);

        // History: finished turns, then the current question and answer.
        var conversation = new StackPanel { Margin = windowChrome ? new Thickness(18, 4, 18, 8) : new Thickness(6, 0, 6, 6) };
        _emptyHint = new TextBlock
        {
            Text = Loc.Get("Chat_EmptyHint"),
            Style = StyleOf("SubText"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 6, 0, 6),
            Visibility = Visibility.Collapsed,
        };
        conversation.Children.Add(_emptyHint);
        conversation.Children.Add(_history);
        conversation.Children.Add(_current);
        _current.Children.Add(_currentUser);
        _current.Children.Add(_currentSteps);
        _status = new TextBlock { Style = StyleOf("SubText"), Margin = new Thickness(2, 6, 0, 4), Visibility = Visibility.Collapsed };
        _answerCard = new Border { Child = _answer, Margin = new Thickness(0, 4, 0, 0) };
        _current.Children.Add(_answerCard);
        _current.Children.Add(_status);
        _error = new TextBlock { Foreground = Res("AlertBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 4), Visibility = Visibility.Collapsed };
        _current.Children.Add(_error);
        _answerButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 2) };
        _stop = Small(Loc.Get("Response_Stop"), IconGlyphs.Get("U+E71A"), () => _session.Cancel());
        _current.Children.Add(_answerButtons);
        conversation.Children.Add(_toolSteps);

        _scroller = new ScrollViewer
        {
            Content = conversation,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        _scroller.Resources[typeof(ScrollBar)] = StyleOf("DarkScrollBar");
        Grid.SetRow(_scroller, 1);
        root.Children.Add(_scroller);

        Grid.SetRow(_quickActions, 2);
        root.Children.Add(_quickActions);
        // Attachments, and (P3-3-Fix 1) the hint after pasting text while a picture was on the clipboard too.
        _pictureHint = Small(Loc.Get("Chat_AlsoPicture"), IconGlyphs.Get("U+EB9F"), () => AttachHintPicture());
        _pictureHint.Height = 28;
        _pictureHint.Margin = new Thickness(windowChrome ? 14 : 4, 0, 0, 2);
        _pictureHint.HorizontalAlignment = HorizontalAlignment.Left;
        _pictureHint.Visibility = Visibility.Collapsed;
        _pictureHint.ToolTip = Loc.Get("Chat_AlsoPicture_Tip");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_pictureHint, "ChatAlsoPicture");
        var attachRow = new StackPanel();
        attachRow.Children.Add(_attachments);
        attachRow.Children.Add(_pictureHint);
        Grid.SetRow(attachRow, 3);
        root.Children.Add(attachRow);

        // Input: attach, the field (grows up to 8 lines), stop/send.
        var inputGrid = new Grid { Margin = windowChrome ? new Thickness(14, 4, 14, 14) : new Thickness(4, 4, 4, 2) };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var attach = IconButton(IconGlyphs.Get("U+E723"), Loc.Get("Chat_Attach"), () => { });
        attach.Margin = new Thickness(0, 0, 6, 0);
        attach.VerticalAlignment = VerticalAlignment.Bottom;
        attach.Click += (_, _) => OpenAttachMenu(attach);
        System.Windows.Automation.AutomationProperties.SetAutomationId(attach, "ChatAttach");
        inputGrid.Children.Add(attach);

        _input = new TextBox
        {
            Style = StyleOf("EditTextBox"),
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            MinLines = 1,
            MaxLines = TextInputRules.ChatInputMaxLines,
            MinHeight = 38,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(12, 9, 12, 9),
            FontSize = 14,
        };
        _input.Resources[typeof(ScrollBar)] = StyleOf("DarkScrollBar");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_input, "ResponseInput");
        _input.PreviewKeyDown += OnInputKey;
        CommandManager.AddPreviewCanExecuteHandler(_input, OnInputCanPaste);
        CommandManager.AddPreviewExecutedHandler(_input, OnInputCommand);
        _input.TextChanged += (_, _) =>
        {
            _placeholder!.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _session.Touch();
        };
        Grid.SetColumn(_input, 1);
        inputGrid.Children.Add(_input);
        _placeholder = new TextBlock
        {
            Style = StyleOf("SubText"),
            IsHitTestVisible = false,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(_placeholder, 1);
        inputGrid.Children.Add(_placeholder);
        var send = IconButton(IconGlyphs.Get("U+E724"), Loc.Get("Response_Send"), Send);
        send.Margin = new Thickness(6, 0, 0, 0);
        send.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(send, 2);
        inputGrid.Children.Add(send);
        Grid.SetRow(inputGrid, 4);
        root.Children.Add(inputGrid);

        Content = root;

        PreviewDragOver += OnDragOver;
        PreviewDragEnter += OnDragOver;
        PreviewDrop += OnDrop;
        PreviewKeyDown += OnKey;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _dirty)
            {
                Update();
            }
        };
        Loaded += (_, _) =>
        {
            _session.Changed -= OnSessionChanged;
            _session.Changed += OnSessionChanged;
            Update();
        };
        Unloaded += (_, _) => _session.Changed -= OnSessionChanged;
        _session.Changed += OnSessionChanged;
        Update();
    }

    public ContentActionSession Session => _session;

    /// <summary>Text in the empty input field instead of the core's.</summary>
    public string? Placeholder { get; }

    /// <summary>Title for the window: action · plugin.</summary>
    public string Heading => _session.IsChat ? _session.Action.ModuleName : $"{_session.Action.Action.Label} · {_session.Action.ModuleName}";

    /// <summary>The close button of the window was clicked.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>"Paste" of an answer – the window pastes into the window the chat came from.</summary>
    public event EventHandler<string>? PasteRequested;

    /// <summary>The input field (tests, focus).</summary>
    internal TextBox Input => _input;

    public void FocusInput()
    {
        _input.Focus();
        Keyboard.Focus(_input);
    }

    /// <summary>Attaches images of a clipboard or drag (tests use it with their own data).</summary>
    internal int AttachImages(IDataObject data)
    {
        var added = 0;
        foreach (var (image, name) in ChatImages.Read(data))
        {
            added += AttachPrepared(image, name) ? 1 : 0;
        }

        return added;
    }

    internal bool AttachPrepared(PreparedImage image, string? name)
    {
        if (image.Png is not { } png)
        {
            _host.Toast(image.Problem ?? Loc.Get("Chat_ImageUnreadable"));
            return false;
        }

        var result = _session.Attach(ChatAttachment.FromImage(png, name));
        switch (result)
        {
            case AttachResult.Added:
                if (image.WasScaled)
                {
                    _host.Toast(Loc.Get("Chat_ImageScaled"));
                }

                return true;
            case AttachResult.TooLarge:
                _host.Toast(Loc.F("Chat_ImageTooBig", ChatLimits.MaxImageBytes / (1024 * 1024)));
                return false;
            case AttachResult.TooMany:
                _host.Toast(Loc.F("Chat_TooManyImages", ChatLimits.MaxImages));
                return false;
            default:
                return false;
        }
    }

    // ------------------------------------------------------------------ updates

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        // P3-3-Fix 2: an answer finished (big buffers of pictures and text are free now) – memory goes back soon.
        var running = _session.IsRunning;
        if (_wasRunning && !running)
        {
            UeBar.App.Infrastructure.MemoryTrim.Soon("a chat answer");
        }

        _wasRunning = running;
        _dirty = true;
        if (_renderPending)
        {
            return;
        }

        _renderPending = true;

        // Coalesces the many small pieces of a streamed answer into one redraw per frame – no timer. A view that is not
        // visible (closed bar) draws nothing; it catches up when it is shown again.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _renderPending = false;
            if (IsVisible || !IsLoaded)
            {
                Update();
            }
        });
    }

    /// <summary>How often the view was drawn anew (tests: nothing while it is not visible).</summary>
    internal int Renders { get; private set; }

    internal void Update()
    {
        _dirty = false;
        Renders++;
        var turns = _session.Turns;
        if (turns.Count != _shownTurns)
        {
            _history.Children.Clear();
            for (var i = 0; i < turns.Count; i++)
            {
                var turn = turns[i];
                var own = turn.ActionId == _session.Action.Action.Id ? null : turn.ActionId; // only a quick action gets a label
                _history.Children.Add(UserBlock(turn.Question, i == 0 ? _session.Content : turn.Attachments, own));
                _history.Children.Add(StepsIn(i));
                var view = MarkdownView.Create();
                MarkdownView.Render(view, turn.Answer);
                _history.Children.Add(new Border { Child = view, Margin = new Thickness(0, 4, 0, 0) });
                var index = i;
                _history.Children.Add(AnswerButtons(() => _session.ResultTextOf(index), ReplacesContent(own), null));
                _history.Children.Add(StepsAfter(i + 1));
            }

            _shownTurns = turns.Count;
            _shownSteps = -1;
        }

        if (_session.ToolStepsVersion != _shownSteps)
        {
            _shownSteps = _session.ToolStepsVersion;
            RefreshSteps(turns.Count);
        }

        // The current turn: question with its attachments, then the answer.
        _currentUser.Children.Clear();
        if (_session.HasStarted)
        {
            _currentUser.Children.Add(UserBlock(_session.CurrentQuestion, turns.Count == 0 ? _session.Content : _session.CurrentAttachments, _session.CurrentActionId));
        }

        var answer = _session.CurrentAnswer;
        if (!string.Equals(answer, _shownAnswer, StringComparison.Ordinal))
        {
            MarkdownView.Render(_answer, answer);
            _shownAnswer = answer;
        }

        _answerCard.Visibility = answer.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var status = _session.IsRunning ? _session.Status ?? Loc.Get("Response_Working") : null;
        _status.Text = status ?? "";
        _status.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        _error.Text = _session.Error is { } error ? ErrorText(error) : "";
        _error.Visibility = _session.Error is null ? Visibility.Collapsed : Visibility.Visible;

        _answerButtons.Children.Clear();
        if (_session.HasStarted && (answer.Length > 0 || _session.IsRunning))
        {
            if (!_session.IsRunning && answer.Length > 0)
            {
                _answerButtons.Children.Add(AnswerButtons(() => _session.ResultText, ReplacesContent(_session.CurrentActionId), null));
            }
            else
            {
                _answerButtons.Children.Add(_stop);
            }
        }

        _emptyHint.Visibility = !_session.HasStarted && turns.Count == 0 && _session.IsChat ? Visibility.Visible : Visibility.Collapsed;
        _placeholder.Text = Placeholder ?? Loc.Get(!_session.HasStarted && (_session.IsChat || _session.Action.Action.AsksQuestion) ? "Chat_Placeholder" : "Response_FollowUpPlaceholder");
        _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateAttachments();
        UpdateQuickActions(turns.Count);
        UpdateOptions();
        UpdateRole();
        if (_session.IsRunning)
        {
            _scroller.ScrollToEnd();
        }
    }

    private void RefreshSteps(int turns)
    {
        // Steps after the last finished turn sit below the current turn; earlier ones in the history blocks. Steps of an
        // answer (P3-4) sit between its question and its answer.
        var steps = _session.ToolSteps;
        foreach (var holder in _history.Children.OfType<StackPanel>().Where(p => p.Tag is (int, bool)))
        {
            var (turn, during) = ((int, bool))holder.Tag;
            FillSteps(holder, steps, turn, during);
        }

        FillSteps(_toolSteps, steps, turns, during: false);
        FillSteps(_currentSteps, steps, turns, during: true);
        _alwaysTicked.IntersectWith(steps.Where(s => s.State == ToolStepState.Proposed).Select(s => s.Id));
    }

    private StackPanel StepsAfter(int afterTurn) => StepsHolder(afterTurn, during: false);

    private StackPanel StepsIn(int turn) => StepsHolder(turn, during: true);

    private StackPanel StepsHolder(int turn, bool during)
    {
        var holder = new StackPanel { Tag = (turn, during) };
        FillSteps(holder, _session.ToolSteps, turn, during);
        return holder;
    }

    private void FillSteps(StackPanel holder, IReadOnlyList<ChatToolStep> steps, int turn, bool during)
    {
        holder.Children.Clear();
        foreach (var step in steps.Where(s => s.AfterTurn == turn && s.DuringTurn == during))
        {
            holder.Children.Add(ToolStepCard(step));
        }
    }

    private bool ReplacesContent(string? actionId)
    {
        if (actionId is null)
        {
            return _session.Action.Action.ReplacesContent;
        }

        return _session.QuickActions().FirstOrDefault(a => a.Action.Id == actionId)?.Action.ReplacesContent ?? false;
    }

    private void UpdateAttachments()
    {
        var pending = _session.PendingAttachments;
        var key = string.Join(',', pending.Select(a => a.Id));
        if (key == _attachKey)
        {
            return;
        }

        _attachKey = key;
        _attachments.Children.Clear();
        foreach (var attachment in pending)
        {
            _attachments.Children.Add(AttachmentChip(attachment));
        }

        _attachments.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateQuickActions(int turns)
    {
        var actions = _session.QuickActions();
        var key = $"{turns}|{_attachKey}|{_session.IsRunning}|{string.Join(',', actions.Select(a => a.Action.Id + a.Action.Label))}";
        if (key == _quickKey)
        {
            return;
        }

        _quickKey = key;
        _quickActions.Children.Clear();
        foreach (var action in actions)
        {
            var entry = action;
            var button = Small(action.Action.Label, IconGlyphs.Get(action.Action.Icon ?? "U+E8BD"), () => RunQuickAction(entry));
            button.Margin = new Thickness(0, 0, 6, 6);
            button.Height = 28;
            button.ToolTip = action.Action.Description;
            button.IsEnabled = !_session.IsRunning;
            _quickActions.Children.Add(button);
        }

        _quickActions.Visibility = actions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateOptions()
    {
        var options = _session.Options;
        _updatingOptions = true;
        try
        {
            var ids = _options.Items.OfType<ComboBoxItem>().Select(i => (string)i.Tag).ToList();
            if (!ids.SequenceEqual(options.Select(o => o.Id)))
            {
                _options.Items.Clear();
                foreach (var option in options)
                {
                    _options.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Id, Style = StyleOf("DarkComboBoxItem") });
                }
            }

            _options.SelectedItem = _options.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _session.SelectedOption);
            _options.Visibility = options.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _options.IsEnabled = !_session.IsRunning;
        }
        finally
        {
            _updatingOptions = false;
        }
    }

    private static string ErrorText(string error) => error switch
    {
        "timeout" => Loc.Get("Response_Timeout"),
        "module" => Loc.Get("Response_ModuleGone"),
        "role" => Loc.Get("Chat_RoleGone"),
        "error" => Loc.Get("Response_Error"),
        _ => error,
    };

    // ------------------------------------------------------------------ input

    private void OnInputKey(object sender, KeyEventArgs e)
    {
        // Enter sends, Shift+Enter is a new line (the field takes returns).
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            Send();
        }
    }

    /// <summary>
    /// P3-3-Fix 1 – the cause of "Ctrl+V takes no picture": the text box's own Paste can run only when the clipboard has
    /// text, so with a picture alone Ctrl+V did nothing and the handler never ran. Now the chat says "can paste" for
    /// pictures and image files too, and decides itself (<see cref="ChatPasteRules"/>).
    /// </summary>
    private void OnInputCanPaste(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste)
        {
            return;
        }

        try
        {
            if (Clipboard.GetDataObject() is { } data && ChatImages.Decide(data).Kind != ChatPasteKind.Nothing)
            {
                e.CanExecute = true;
                e.Handled = true;
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            // another app holds the clipboard for a moment – the text box decides as usual
        }
    }

    private void OnInputCommand(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste)
        {
            return;
        }

        try
        {
            if (Clipboard.GetDataObject() is { } data)
            {
                e.Handled = true;
                PasteFrom(data);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            // another app holds the clipboard – the normal paste tries again
        }
    }

    /// <summary>Ctrl+V with this data: text into the field, or the pictures as attachments, or both with a hint (tests use it with own data).</summary>
    internal ChatPaste PasteFrom(IDataObject data)
    {
        var decision = ChatImages.Decide(data);
        switch (decision.Kind)
        {
            case ChatPasteKind.Images:
                AttachImages(data);
                break;
            case ChatPasteKind.Text or ChatPasteKind.TextWithImageHint:
                InsertText(ChatImages.Text(data) ?? "");
                if (decision.Kind == ChatPasteKind.TextWithImageHint)
                {
                    // P3-3-Fix 2: the single pictures of the document (Word, a browser), read now – the clipboard may change –
                    // and kept in memory only while the hint shows. The picture of the whole selection only when the data
                    // says nothing about its pictures (no HTML, no RTF).
                    var pictures = ChatImages.DocumentPictures(data, out var described);
                    IReadOnlyList<PreparedImage> prepared = described
                        ? [.. pictures.Select(ChatImages.FromBytes).Where(p => p.Png is not null)]
                        : ChatImages.ReadPicture(data) is { Png: not null } one ? [one] : [];
                    ShowPictureHint(prepared);
                    if (prepared.Count == 0)
                    {
                        decision = decision with { Kind = ChatPasteKind.Text };
                    }
                }

                break;
        }

        if (decision.IgnoredFiles > 0)
        {
            _host.Toast(Loc.F("Chat_FilesIgnored", decision.IgnoredFiles));
        }

        return decision;
    }

    private void InsertText(string text)
    {
        var start = _input.SelectionStart;
        _input.SelectedText = text;
        _input.SelectionLength = 0;
        _input.CaretIndex = start + text.Length;
    }

    private void ShowPictureHint(IReadOnlyList<PreparedImage> pictures)
    {
        _hintPictures = [.. pictures.Where(p => p.Png is not null).Take(ChatLimits.MaxImages)];
        _pictureHint.Visibility = _hintPictures.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (((StackPanel)_pictureHint.Content).Children.OfType<TextBlock>().LastOrDefault() is { } label)
        {
            label.Text = _hintPictures.Count > 1 ? Loc.F("Chat_AlsoPictures", _hintPictures.Count) : Loc.Get("Chat_AlsoPicture");
        }

        _hintTimer?.Stop();
        if (_hintPictures.Count == 0)
        {
            return;
        }

        _hintTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = ChatPasteRules.HintTime };
        _hintTimer.Tick -= OnHintTimeout;
        _hintTimer.Tick += OnHintTimeout;
        _hintTimer.Start();
    }

    private void OnHintTimeout(object? sender, EventArgs e) => ShowPictureHint([]);

    /// <summary>The hint was clicked: every picture of it becomes an attachment, in the order of the document.</summary>
    internal int AttachHintPicture()
    {
        var pictures = _hintPictures;
        ShowPictureHint([]);
        var added = pictures.Count(p => AttachPrepared(p, null));
        FocusInput();
        return added;
    }

    /// <summary>How many pictures the hint would attach (tests).</summary>
    internal int PictureHintCount => _hintPictures.Count;

    /// <summary>The hint "also a picture" shows (tests).</summary>
    internal bool PictureHintShown => _pictureHint.Visibility == Visibility.Visible;

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _session.IsRunning)
        {
            e.Handled = true;
            _session.Cancel();
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            _ = CopyAsync(_session.ResultText);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (ChatImages.HasImage(e.Data))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (ChatImages.HasImage(e.Data))
        {
            e.Handled = true;
            AttachImages(e.Data);
            FocusInput();
        }
    }

    private void Send()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 && _session.PendingAttachments.Count == 0 && (_session.HasStarted || _session.IsChat))
        {
            return;
        }

        _input.Clear();
        _ = _session.SendAsync(text.Length == 0 ? null : text);
    }

    private void RunQuickAction(ContentActionEntry action)
    {
        var text = _input.Text.Trim();
        _input.Clear();
        _ = _session.RunQuickActionAsync(action.Action.Id, text.Length == 0 ? null : text);
        FocusInput();
    }

    private void OnOptionChosen()
    {
        if (_updatingOptions || _options.SelectedItem is not ComboBoxItem { Tag: string id } || id == _session.SelectedOption)
        {
            return;
        }

        _ = _session.SelectOptionAsync(id);
    }

    // ------------------------------------------------------------------ role (P4-1)

    /// <summary>What the role button says; null = not shown (tests).</summary>
    internal string? RoleShown => _role.Visibility == Visibility.Visible ? _roleText.Text : null;

    private void UpdateRole()
    {
        _role.Visibility = _session.OffersRoles ? Visibility.Visible : Visibility.Collapsed;
        _roleText.Text = _session.RoleName is { } name ? Loc.F("Chat_Role", name) : Loc.Get("Chat_RoleNone");
        _roleText.Foreground = Res(_session.RoleKey is null ? "SubTextBrush" : "TextBrush");
        System.Windows.Automation.AutomationProperties.SetName(_role, _roleText.Text);
        _role.ToolTip = _session.RoleKey is null ? Loc.Get("Chat_RoleTip") : $"{_roleText.Text}\n{Loc.Get("Chat_RoleTip")}";
    }

    /// <summary>The list of roles – read when it is opened (off the UI thread), so a new folder shows up at once.</summary>
    private async Task OpenRoleMenuAsync()
    {
        _role.IsEnabled = false;
        IReadOnlyList<AssistantRoleEntry> roles;
        try
        {
            roles = await _session.GetRolesAsync();
        }
        finally
        {
            _role.IsEnabled = true;
        }

        if (IsVisible)
        {
            RoleMenu(roles).IsOpen = true;
        }
    }

    internal ContextMenu RoleMenu(IReadOnlyList<AssistantRoleEntry> roles)
    {
        var menu = new ContextMenu { Style = StyleOf("DarkContextMenu"), PlacementTarget = _role, Placement = PlacementMode.Bottom };
        menu.Items.Add(RoleItem(Loc.Get("Chat_RoleNoneItem"), IconGlyphs.Get("U+E711"), null));
        foreach (var entry in roles)
        {
            var item = RoleItem(entry.Role.Name, IconGlyphs.Get(entry.Role.Icon ?? "U+E7BE"), entry);
            item.ToolTip = entry.Role.Description;
            item.InputGestureText = entry.Role.ShortName ?? "";
            menu.Items.Add(item);
        }

        if (roles.Count == 0)
        {
            var hint = MenuItem(Loc.Get("Chat_RolesEmpty"), "", () => { });
            hint.IsEnabled = false;
            menu.Items.Add(hint);
        }

        return menu;

        MenuItem RoleItem(string header, string glyph, AssistantRoleEntry? entry)
        {
            var item = MenuItem(header, glyph, () =>
            {
                _session.ChooseRole(entry);
                FocusInput();
            });
            item.IsChecked = string.Equals(_session.RoleKey, entry?.Key, StringComparison.OrdinalIgnoreCase);
            return item;
        }
    }

    private void NewChat()
    {
        _session.Clear();
        _shownTurns = -1;
        _attachKey = "-";
        _input.Clear();
        Update();
        FocusInput();
    }

    private void OpenAttachMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { Style = StyleOf("DarkContextMenu"), PlacementTarget = anchor, Placement = PlacementMode.Top };
        menu.Items.Add(MenuItem(Loc.Get("Chat_AttachFile"), IconGlyphs.Get("U+E8E5"), ChooseFiles));
        menu.Items.Add(MenuItem(Loc.Get("Chat_AttachScreen"), IconGlyphs.Get("U+E722"), () => _ = CaptureAsync()));
        menu.IsOpen = true;
    }

    private static MenuItem MenuItem(string header, string glyph, Action click)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = StyleOf("DarkMenuItem"),
            Tag = glyph,
        };
        item.Click += (_, _) => click();
        return item;
    }

    private void ChooseFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Title = Loc.Get("Chat_AttachFile"),
            Filter = $"{Loc.Get("Chat_ImageFiles")}|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic|{Loc.Get("Chat_AllFiles")}|*.*",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            foreach (var file in dialog.FileNames)
            {
                AttachPrepared(ChatImages.FromFile(file), System.IO.Path.GetFileName(file));
            }
        }

        FocusInput();
    }

    private async Task CaptureAsync()
    {
        var window = _windowChrome ? Window.GetWindow(this) : null;
        var png = await _host.PickScreenAreaAsync(window);
        if (png is { Length: > 0 })
        {
            AttachPrepared(ChatImages.FromBytes(png), Loc.Get("Chat_ScreenArea"));
        }

        FocusInput();
    }

    private async Task CopyAsync(string text)
    {
        if (text.Length > 0)
        {
            var ok = await _host.CopyAsync(text);
            _host.Toast(ok ? Loc.Get("Response_Copied") : Loc.Get("Response_CopyFailed"));
        }
    }

    // ------------------------------------------------------------------ pieces

    /// <summary>The user's message: the action (a quick action), what was attached, the text.</summary>
    private FrameworkElement UserBlock(string? question, ContentItem? attached, string? actionId)
    {
        var block = new StackPanel { Margin = new Thickness(0, 10, 0, 2) };
        if (actionId is not null && _session.QuickActions().FirstOrDefault(a => a.Action.Id == actionId) is { } action)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            label.Children.Add(new TextBlock { Style = StyleOf("IconText"), Text = IconGlyphs.Get(action.Action.Icon ?? "U+E8BD"), FontSize = 12, Foreground = Res("AccentBrush"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new TextBlock { Text = action.Action.Label, FontSize = 12, Foreground = Res("AccentBrush"), VerticalAlignment = VerticalAlignment.Center });
            block.Children.Add(label);
        }

        if (attached is { IsEmpty: false } content)
        {
            var row = new WrapPanel();
            foreach (var png in content.AllImages)
            {
                row.Children.Add(ImageThumb(png, 64));
            }

            if (content.Text is { Length: > 0 } text)
            {
                row.Children.Add(new TextBlock
                {
                    Text = Shorten(text, 160),
                    Style = StyleOf("SubText"),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 520,
                    Margin = new Thickness(0, 0, 8, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            if (content.Files is { Count: > 0 } files)
            {
                row.Children.Add(new TextBlock { Text = string.Join(", ", files.Select(System.IO.Path.GetFileName)), Style = StyleOf("SubText"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 });
            }

            block.Children.Add(row);
        }

        if (question is { Length: > 0 } q)
        {
            block.Children.Add(new Border
            {
                Background = Res("TabInactiveBrush"),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 7, 12, 7),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0),
                Child = new TextBlock { Text = q, TextWrapping = TextWrapping.Wrap, FontSize = 14 },
            });
        }

        return block;
    }

    /// <summary>P3-3-Fix 2: each picture is decoded once per size – the history is drawn anew with every turn.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Dictionary<int, System.Windows.Media.Imaging.BitmapImage?>> _thumbs = new();

    private FrameworkElement ImageThumb(byte[] png, int height)
    {
        var sizes = _thumbs.GetOrCreateValue(png);
        if (!sizes.TryGetValue(height, out var image))
        {
            image = ChatImages.Thumbnail(png, height * 2);
            sizes[height] = image;
        }

        var button = new Button
        {
            Style = StyleOf("BarButton"),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 8, 4),
            Cursor = Cursors.Hand,
            ToolTip = Loc.Get("Chat_ImageOpen"),
            Content = new Border
            {
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Child = image is null
                    ? new TextBlock { Text = Loc.Get("Response_Image"), Style = StyleOf("SubText"), Margin = new Thickness(8) }
                    : new Image { Source = image, Height = height, MaxWidth = height * 3, Stretch = Stretch.Uniform },
            },
        };
        button.Click += (_, _) => _host.ShowImage(png, Window.GetWindow(this));
        return button;
    }

    private FrameworkElement AttachmentChip(ChatAttachment attachment)
    {
        var chip = new Border
        {
            Background = Res("TabInactiveBrush"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(6, 4, 2, 4),
            Margin = new Thickness(0, 0, 6, 4),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (attachment.Png is { } png)
        {
            row.Children.Add(ImageThumb(png, 36));
        }
        else
        {
            row.Children.Add(new TextBlock
            {
                Text = attachment.Files is { Count: > 0 } files
                    ? string.Join(", ", files.Take(3).Select(System.IO.Path.GetFileName)) + (files.Count > 3 ? $" +{files.Count - 3}" : "")
                    : Shorten(attachment.Text ?? "", 60),
                FontSize = 12,
                MaxWidth = 260,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0),
                ToolTip = attachment.Title,
            });
        }

        var remove = IconButton(IconGlyphs.Get("U+E711"), Loc.Get("Chat_RemoveAttachment"), () =>
        {
            _session.RemoveAttachment(attachment.Id);
            FocusInput();
        });
        remove.Width = 24;
        remove.Height = 24;
        remove.Padding = new Thickness(0); // P3-3-Fix 1: with the button's padding the ✕ was cut to a "›"
        remove.HorizontalContentAlignment = HorizontalAlignment.Center;
        ((TextBlock)remove.Content).FontSize = 10;
        row.Children.Add(remove);
        chip.Child = row;
        return chip;
    }

    private FrameworkElement AnswerButtons(Func<string> text, bool replaces, Button? extra)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
        var copy = Small(Loc.Get("Response_Copy"), IconGlyphs.Get("U+E8C8"), () => _ = CopyAsync(text()), accent: replaces && _session.PasteTarget is null);
        copy.ToolTip = Loc.Get("Response_CopyTip");
        var pin = Small(Loc.Get("Response_Pin"), IconGlyphs.Get("U+E718"), () =>
        {
            var value = text();
            if (value.Length > 0)
            {
                _host.Toast(_host.Pin(value, _session.Action.Action.Label) ? Loc.Get("Response_Pinned") : Loc.Get("Response_PinFailed"));
            }
        });
        if (_session.PasteTarget is not null)
        {
            var paste = Small(Loc.Get("Response_Paste"), IconGlyphs.Get("U+E77F"), () => PasteRequested?.Invoke(this, text()), accent: replaces);
            paste.ToolTip = Loc.Get("Response_PasteTip");
            row.Children.Add(replaces ? paste : copy);
            row.Children.Add(replaces ? copy : paste);
        }
        else
        {
            row.Children.Add(copy);
        }

        row.Children.Add(pin);
        if (extra is not null)
        {
            row.Children.Add(extra);
        }

        return row;
    }

    private FrameworkElement ToolStepCard(ChatToolStep step)
    {
        // P3-4: a read step or a done step is one small line ("✓ Light 'Room' turned on"); a question is a card with
        // "Run" / "Reject" and, where allowed, "Always allow this action".
        if (step.State != ToolStepState.Proposed && step.DuringTurn)
        {
            return StepLine(step);
        }

        var card = new Border
        {
            Background = Res("TileOffBrush"),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 8, 0, 4),
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = step.DuringTurn ? Loc.F("Chat_StepQuestion", step.Title) : step.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (step.Detail is { Length: > 0 } detail)
        {
            panel.Children.Add(new TextBlock { Text = detail, Style = StyleOf("SubText"), TextWrapping = TextWrapping.Wrap });
        }

        if (step.State == ToolStepState.Proposed)
        {
            CheckBox? always = null;
            if (step.AllowAlways)
            {
                always = new CheckBox
                {
                    Style = StyleOf("OneUiSwitch"),
                    Content = new TextBlock { Text = Loc.Get("Chat_StepAlways"), FontSize = 13, TextWrapping = TextWrapping.Wrap },
                    IsChecked = _alwaysTicked.Contains(step.Id),
                    Margin = new Thickness(0, 8, 0, 0),
                    Focusable = true,
                };
                always.Checked += (_, _) => _alwaysTicked.Add(step.Id);
                always.Unchecked += (_, _) => _alwaysTicked.Remove(step.Id);
                panel.Children.Add(always);
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(Small(Loc.Get(step.DuringTurn ? "Chat_StepRun" : "Chat_StepApprove"), IconGlyphs.Get("U+E8FB"), () =>
            {
                var tick = always?.IsChecked == true;
                _alwaysTicked.Remove(step.Id);
                _session.ResolveToolStep(step.Id, approve: true, always: tick);
            }, accent: true));
            buttons.Children.Add(Small(Loc.Get("Chat_StepReject"), IconGlyphs.Get("U+E711"), () =>
            {
                _alwaysTicked.Remove(step.Id);
                _session.ResolveToolStep(step.Id, approve: false);
            }));
            panel.Children.Add(buttons);
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = Loc.Get("Chat_Step_" + step.State), Style = StyleOf("SubText") });
        }

        card.Child = panel;
        return card;
    }

    /// <summary>A step that ran or did not run: mark, title, state, and "Undo" where possible.</summary>
    private FrameworkElement StepLine(ChatToolStep step)
    {
        var (glyph, brush) = step.State switch
        {
            ToolStepState.Done => ("U+E73E", Res("AccentBrush")),
            ToolStepState.Running or ToolStepState.Approved => ("U+E916", Res("SubTextBrush")),
            ToolStepState.Undone => ("U+E7A7", Res("SubTextBrush")),
            _ => ("U+E711", Res("AlertBrush")),
        };
        var row = new DockPanel { Margin = new Thickness(2, step.Kind == AgentToolKind.Read ? 2 : 4, 0, 2), LastChildFill = true };
        var mark = new TextBlock { Style = StyleOf("IconText"), Text = IconGlyphs.Get(glyph), FontSize = 12, Foreground = brush, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        if (step.CanUndo && step.State == ToolStepState.Done)
        {
            var undo = Small(Loc.Get("Chat_StepUndo"), IconGlyphs.Get("U+E7A7"), () => _ = _session.UndoToolStepAsync(step.Id));
            undo.Height = 26;
            undo.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(undo, Dock.Right);
            row.Children.Add(undo);
        }

        var state = step.State switch
        {
            ToolStepState.Done => step.UndoFailed ? Loc.Get("Chat_StepUndoFailed") : null,
            _ => Loc.Get("Chat_Step_" + step.State),
        };
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = step.Kind == AgentToolKind.Read ? 12 : 13, VerticalAlignment = VerticalAlignment.Center };
        text.Inlines.Add(new System.Windows.Documents.Run(step.Title) { Foreground = step.Kind == AgentToolKind.Read ? Res("SubTextBrush") : Res("TextBrush") });
        if (state is not null)
        {
            text.Inlines.Add(new System.Windows.Documents.Run(" · " + state) { Foreground = Res("SubTextBrush") });
        }

        if (step.Detail is { Length: > 0 } detail && step.State is ToolStepState.Failed or ToolStepState.Stopped or ToolStepState.Done)
        {
            text.Inlines.Add(new System.Windows.Documents.Run(" – " + detail) { Foreground = Res("SubTextBrush") });
        }

        if (step.Image is not { } picture)
        {
            row.Children.Add(text);
            return row;
        }

        // P3-5: a screenshot of a tool – small below the line; a click opens it large.
        var withPicture = new StackPanel();
        withPicture.Children.Add(text);
        var thumb = ImageThumb(picture, 56);
        thumb.HorizontalAlignment = HorizontalAlignment.Left;
        thumb.Margin = new Thickness(0, 4, 0, 2);
        withPicture.Children.Add(thumb);
        row.Children.Add(withPicture);
        return row;
    }

    private static string Shorten(string text, int max)
    {
        var line = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return Loc.F("Response_Quote", line.Length <= max ? line : line[..(max - 3)] + "…");
    }

    private static Button IconButton(string glyph, string tip, Action click)
    {
        var button = new Button
        {
            Style = StyleOf("BarButton"),
            Width = 34,
            Height = 34,
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = tip,
            Background = Brushes.Transparent,
            Content = new TextBlock { Style = StyleOf("IconText"), Text = glyph, FontSize = 14 },
        };
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private static Button Small(string text, string glyph, Action click, bool accent = false)
    {
        var button = Button(text, click, accent, glyph);
        button.Height = 30;
        button.Margin = new Thickness(0, 0, 8, 0);
        return button;
    }
}
