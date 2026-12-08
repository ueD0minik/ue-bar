// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Windows;
using System.Windows.Threading;
using UeBar.App.ClipHistory;
using UeBar.App.Infrastructure;
using UeBar.App.Localization;
using UeBar.Bar;
using UeBar.Core.Logging;
using UeBar.Core.Modules;
using UeBar.Core.Pins;
using UeBar.Sdk;

namespace UeBar.App.ContentActions;

/// <summary>
/// The app's side of content actions (P3-1): the list of actions in the choice popup and the chat windows (P3-3, before:
/// answer windows). Copy, paste and pin of an answer go through the app's own clipboard, paste and pin services (as the
/// host, not as a module). Several windows may be open – a chat action has one; each forgets its conversation when it
/// closes. The place of the chat window is remembered per device (settings section "chatWindow").
/// </summary>
internal sealed class ContentActionUi : IHostContentActionUi, IChatHost
{
    /// <summary>Writer ID of the answer window for the clipboard (the history then shows it like the pins' "Copy").</summary>
    public const string HostId = "content-actions";

    private readonly Dispatcher _dispatcher;
    private readonly ChoicePopupHost _popup;
    private readonly ClipboardAccess _clipboard;
    private readonly PasteService _paste;
    private readonly PinManager _pins;
    private readonly IUeLogger _log;
    private readonly List<ChatWindow> _open = [];

    public ContentActionUi(Dispatcher dispatcher, ChoicePopupHost popup, ClipboardAccess clipboard, PasteService paste, PinManager pins, IUeLogger log)
    {
        _dispatcher = dispatcher;
        _popup = popup;
        _clipboard = clipboard;
        _paste = paste;
        _pins = pins;
        _log = log;
    }

    /// <summary>Where the chat window's place is kept (null = not remembered, e.g. in tests).</summary>
    public UeBar.Core.Settings.SettingsService? Settings { get; set; }

    /// <summary>The core's screen area picker for "Attach image → Screen area".</summary>
    public IScreenAreaPicker? ScreenAreaPicker { get; set; }

    /// <summary>Short notices ("Copied"); null = none.</summary>
    public Action<string>? Notice { get; set; }

    public int OpenWindows => _open.Count;

    public async Task<ContentActionEntry?> ChooseAsync(IReadOnlyList<ContentActionEntry> actions, ContentItem content, ContentActionStart start, CancellationToken cancellationToken)
    {
        var items = actions.Select((a, i) => new ChoiceItem(i.ToString(System.Globalization.CultureInfo.InvariantCulture), a.Action.Label)
        {
            Detail = a.Action.Description is { Length: > 0 } d ? $"{d} · {a.ModuleName}" : a.ModuleName,
            Icon = a.Action.Icon ?? "U+E8BD",
            Group = actions.Select(x => x.ModuleId).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 ? a.ModuleName : null,
            SearchText = $"{a.Action.Label} {a.Action.Description} {a.ModuleName}",
        }).ToList();
        var request = new ChoicePopupRequest(items)
        {
            Title = Loc.Get("Actions_Title"),
            Hint = Describe(content),
            Placeholder = Loc.Get("Actions_Search"),
            EmptyText = Loc.Get("Actions_None"),
            Actions = [new ChoiceAction("run", Loc.Get("Actions_Run")) { Icon = "U+E768" }],
            Placement = start.Placement,
        };
        var choice = await _popup.ShowAsync(HostId, request, cancellationToken).ConfigureAwait(false);
        return choice is not null && int.TryParse(choice.ItemId, System.Globalization.CultureInfo.InvariantCulture, out var index) && index >= 0 && index < actions.Count
            ? actions[index]
            : null;
    }

    public void Show(ContentActionSession session) => _dispatcher.BeginInvoke(() =>
    {
        try
        {
            var window = new ChatWindow(session, this);
            _open.Add(window);
            var placed = session.IsChat && Restore(window);
            if (!placed)
            {
                window.SourceInitialized += (_, _) => window.PlaceNearMouse();
            }

            window.Show();
            if (!placed)
            {
                window.PlaceNearMouse();
            }
        }
        catch (Exception ex)
        {
            _log.Error(null, "Chat window could not be opened", ex);
            session.Dispose();
        }
    });

    /// <summary>P3-3: the chat is open already – to the front (Win+Alt+C again).</summary>
    public void Activate(ContentActionSession session) => _dispatcher.BeginInvoke(() =>
    {
        if (_open.FirstOrDefault(w => ReferenceEquals(w.Session, session)) is { } window)
        {
            window.BringToFront();
        }
    });

    /// <summary>The open chat window of a session (tests).</summary>
    internal ChatWindow? WindowOf(ContentActionSession session) => _open.FirstOrDefault(w => ReferenceEquals(w.Session, session));

    /// <summary>The saved place of the chat window, if it is still on a screen.</summary>
    private bool Restore(ChatWindow window)
    {
        if (Settings is null)
        {
            return false;
        }

        var saved = Settings.GetSection<ChatWindowSettings>(ChatWindowSettings.SectionName);
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var scale = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
        var areas = System.Windows.Forms.Screen.AllScreens
            .Select(s => new DipRect(s.WorkingArea.Left / scale, s.WorkingArea.Top / scale, s.WorkingArea.Width / scale, s.WorkingArea.Height / scale))
            .ToList();
        if (ChatPlacement.Restore(saved, areas) is not { } place)
        {
            return false;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top, window.Width, window.Height) = (place.X, place.Y, place.Width, place.Height);
        return true;
    }

    /// <summary>Keeps the place of a chat window (only chats – one window per chat).</summary>
    internal void RememberPlacement(ChatWindow window)
    {
        if (Settings is null || !window.Session.IsChat || window.WindowState != WindowState.Normal || !window.IsLoaded)
        {
            return;
        }

        try
        {
            Settings.SetSection(ChatWindowSettings.SectionName, ChatPlacement.Save(new DipRect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _log.Warn(null, $"Chat window place not saved: {ex.Message}");
        }
    }

    /// <summary>Closes every answer window (e.g. at exit) – the conversations are gone.</summary>
    public void CloseAll()
    {
        foreach (var window in _open.ToList())
        {
            UeBar.App.Infrastructure.SafeWindows.Close(window);
        }
    }

    internal void Closed(ChatWindow window) => _open.Remove(window);

    public async Task<byte[]?> PickScreenAreaAsync(Window? hide)
    {
        if (ScreenAreaPicker is not { } picker)
        {
            return null;
        }

        // The chat window goes out of the way (also when it is not hidden from captures), and comes back in any case.
        var wasVisible = hide?.IsVisible == true;
        if (wasVisible)
        {
            hide!.Hide();
            await Task.Delay(80);
        }

        try
        {
            var result = await picker.PickScreenAreaAsync(new ScreenAreaRequest(ScreenAreaMode.Region), CancellationToken.None);
            return result?.Image;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            _log.Warn(null, $"Screen area for the chat failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (wasVisible && UeBar.App.Infrastructure.SafeWindows.Show(hide!))
            {
                hide!.Activate();
            }
        }
    }

    public void ShowImage(byte[] png, Window? owner)
    {
        try
        {
            new ImageViewWindow(png).Show();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _log.Warn(null, $"Image could not be shown: {ex.Message}");
        }
    }

    public Task<bool> CopyAsync(string text) => _clipboard.SetContentAsync(HostId, new ClipboardContent { Text = text }, CancellationToken.None);

    public Task<bool> PasteAsync(string text, PasteTarget target) => _paste.PasteAsync(HostId, new ClipboardContent { Text = text }, target, CancellationToken.None);

    public bool Pin(string text, string title) => _pins.CreateText(text, title) is not null;

    public void Toast(string text) => Notice?.Invoke(text);

    /// <summary>P3-1-Fix 1: an action could not start – a visible notice instead of nothing.</summary>
    public void ShowProblem(ContentActionProblem problem, string? actionLabel) => Toast(problem == ContentActionProblem.WrongContent
        ? Loc.F("Actions_WrongContent", actionLabel ?? "")
        : Loc.Get("Actions_Gone"));

    private static string Describe(ContentItem content) =>
        content.Text is { Length: > 0 } text ? Loc.F("Actions_Text", text.Length)
        : content.ImagePng is { Length: > 0 } ? Loc.Get("Actions_Image")
        : content.Files is { Count: > 0 } files ? Loc.F("Actions_Files", files.Count)
        : "";
}
