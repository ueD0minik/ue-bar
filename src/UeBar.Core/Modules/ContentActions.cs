// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Diagnostics;
using System.Text;
using UeBar.Core.Logging;
using UeBar.Sdk;

namespace UeBar.Core.Modules;

/// <summary>The app's part of content actions (P3-1): the list of actions and the answer window. No content is kept.</summary>
public interface IHostContentActionUi
{
    /// <summary>The user picks one of <paramref name="actions"/> for the content (null = none).</summary>
    Task<ContentActionEntry?> ChooseAsync(IReadOnlyList<ContentActionEntry> actions, ContentItem content, ContentActionStart start, CancellationToken cancellationToken);

    /// <summary>Opens the answer window for the session (the window owns it from now on and disposes it when it closes).</summary>
    void Show(ContentActionSession session);

    /// <summary>P3-1-Fix 1: an action could not start – the user sees why (never silently nothing).</summary>
    void ShowProblem(ContentActionProblem problem, string? actionLabel)
    {
    }

    /// <summary>P3-3: the window of this (chat) session is open already – bring it to the front.</summary>
    void Activate(ContentActionSession session)
    {
    }
}

/// <summary>Why an action did not start (P3-1-Fix 1).</summary>
public enum ContentActionProblem
{
    /// <summary>The plugin is not running or no longer offers the action.</summary>
    ActionGone,

    /// <summary>The content has no kind the action works with.</summary>
    WrongContent,
}

/// <summary>
/// Content actions of all running modules (P3-1, contract 1.8): who offers what, the list of actions, and the
/// start of one action in an answer window. Content reaches a provider only through <see cref="RunAsync"/>, i.e.
/// when the user started that action – no module is ever told about content otherwise. The log names the action,
/// the kind of content, the duration and errors – never content.
/// </summary>
public sealed class ContentActionService
{
    /// <summary>How long one turn may take (an answer is streamed, so it is long on purpose).</summary>
    public static readonly TimeSpan TurnTimeout = TimeSpan.FromMinutes(5);

    private readonly ModuleRegistry _registry;
    private readonly IUeLogger _log;
    private readonly Lock _lock = new();
    private readonly List<ContentActionSession> _chatWindows = [];
    private readonly Dictionary<string, ContentActionSession> _embedded = new(StringComparer.Ordinal);

    public ContentActionService(ModuleRegistry registry, IUeLogger log)
    {
        _registry = registry;
        _log = log;
        Roles = new UeBar.Core.Agent.AssistantRoleService(registry, log);
    }

    /// <summary>P4-1: the roles plugins offer for conversations.</summary>
    public UeBar.Core.Agent.AssistantRoleService Roles { get; }

    /// <summary>Set by the app; without it nothing can be shown and every start returns false.</summary>
    public IHostContentActionUi? Ui { get; set; }

    /// <summary>P3-4: the tool catalog for assistant plugins; null = no tools.</summary>
    public UeBar.Core.Agent.AgentToolService? AgentTools { get; set; }

    /// <summary>UI language for the requests ("de", "en").</summary>
    public Func<string?>? UiLanguage { get; set; }

    internal ModuleRegistry Registry => _registry;

    internal IUeLogger Log => _log;

    /// <summary>Actions of the running modules that work with at least one of <paramref name="kinds"/>.</summary>
    public IReadOnlyList<ContentActionEntry> GetActions(ContentKinds kinds)
    {
        var result = new List<ContentActionEntry>();
        if (kinds == ContentKinds.None)
        {
            return result;
        }

        foreach (var (entry, provider) in _registry.GetCapabilities<IContentActionProvider>())
        {
            var read = _registry.Invoke(entry.Id, "Read content actions", _ => provider.ContentActions);
            if (!read.Succeeded || read.Value is not { } actions)
            {
                continue;
            }

            foreach (var action in actions)
            {
                if (action is not null && !string.IsNullOrWhiteSpace(action.Id) && !string.IsNullOrWhiteSpace(action.Label) && (action.Kinds & kinds) != 0)
                {
                    result.Add(new ContentActionEntry(entry.Id, entry.DisplayName, action));
                }
            }
        }

        return result;
    }

    /// <summary>The action, if its module runs and offers it right now.</summary>
    public ContentActionEntry? Find(string moduleId, string actionId)
    {
        if (_registry.Find(moduleId) is not { IsAvailable: true } entry || entry.Module is not IContentActionProvider provider)
        {
            return null;
        }

        var read = _registry.Invoke(entry.Id, "Read content actions", _ => provider.ContentActions);
        return read.Succeeded && read.Value?.FirstOrDefault(a => a is not null && string.Equals(a.Id, actionId, StringComparison.Ordinal)) is { } action
            ? new ContentActionEntry(entry.Id, entry.DisplayName, action)
            : null;
    }

    /// <summary>
    /// Starts an action: opens the answer window. Content must have a kind the action works with – only a module's
    /// own chat (<see cref="ContentOrigin.Chat"/> from that module) may start without content.
    /// </summary>
    public bool Run(string? callerModuleId, string moduleId, string actionId, ContentItem content, ContentActionStart? start)
    {
        ArgumentNullException.ThrowIfNull(content);
        start ??= new ContentActionStart();
        if (Ui is not { } ui)
        {
            return false;
        }

        if (Find(moduleId, actionId) is not { } action)
        {
            _log.Warn(callerModuleId, $"Content action {moduleId}/{actionId}: not offered (plugin stopped or action gone)");
            ui.ShowProblem(ContentActionProblem.ActionGone, null);
            return false;
        }

        var ownChat = start.Origin == ContentOrigin.Chat && string.Equals(callerModuleId, moduleId, StringComparison.OrdinalIgnoreCase);

        // P3-3: a chat takes any content as an attachment – when the core (Win+Alt+C) or the plugin itself opens it.
        var chatByUser = action.Action.IsChat && (callerModuleId is null || string.Equals(callerModuleId, moduleId, StringComparison.OrdinalIgnoreCase));
        if ((content.Kinds & action.Action.Kinds) == 0 && !(ownChat && content.IsEmpty) && !chatByUser)
        {
            _log.Warn(callerModuleId, $"Content action {moduleId}/{actionId}: content does not fit ({content.Kinds})");
            ui.ShowProblem(ContentActionProblem.WrongContent, action.Action.Label);
            return false;
        }

        // P3-3: one window per chat action – an open one comes to the front and takes the content and the question.
        if (action.Action.IsChat && OpenChatWindow(moduleId, actionId) is { } open)
        {
            open.PasteTarget = start.PasteTarget ?? open.PasteTarget;
            if (start.RoleKey is { Length: > 0 } role)
            {
                open.UseRole(role);
            }

            var attached = content.IsEmpty ? AttachResult.Empty : open.Attach(content);
            _log.Info(moduleId, $"Content action {actionId}: open chat brought to the front ({(attached == AttachResult.Added ? Describe(content) + " attached" : "nothing attached")}, {start.Origin})");
            ui.Activate(open);
            if (!string.IsNullOrWhiteSpace(start.Question))
            {
                _ = open.SendAsync(start.Question);
            }

            return true;
        }

        var attachOnly = action.Action.IsChat && (start.AttachOnly || content.Kinds != ContentKinds.None && (content.Kinds & action.Action.Kinds) == 0);

        // P3-3-Fix 1: an action that waits for the user's question shows the content at once as an attachment above the
        // field (picture as a preview, text as a short quote, files) – removable with ✕ like any attachment.
        var waits = !attachOnly && action.Action.AsksQuestion && string.IsNullOrWhiteSpace(start.Question);
        var pending = attachOnly || waits;
        var session = new ContentActionSession(this, action, pending ? ContentItem.Empty : content, start);
        if (pending && !content.IsEmpty)
        {
            session.Attach(content);
        }

        if (action.Action.IsChat)
        {
            lock (_lock)
            {
                _chatWindows.Add(session);
            }
        }

        _log.Info(moduleId, $"Content action {actionId} opened ({Describe(content)}{(attachOnly && !content.IsEmpty ? " attached" : "")}, {start.Origin}{(callerModuleId is null ? "" : $", from {callerModuleId}")})");
        ui.Show(session);
        var sends = attachOnly
            ? !string.IsNullOrWhiteSpace(start.Question)
            : !action.Action.AsksQuestion || !string.IsNullOrWhiteSpace(start.Question);
        if (sends)
        {
            _ = session.SendAsync(start.Question);
        }

        return true;
    }

    /// <summary>P3-3: the first chat action (<see cref="ContentActionInfo.IsChat"/>) of the running modules, or null.</summary>
    public ContentActionEntry? FindChat()
    {
        foreach (var (entry, provider) in _registry.GetCapabilities<IContentActionProvider>())
        {
            var read = _registry.Invoke(entry.Id, "Read content actions", _ => provider.ContentActions);
            if (read.Succeeded && read.Value?.FirstOrDefault(a => a is { IsChat: true } && !string.IsNullOrWhiteSpace(a.Id) && !string.IsNullOrWhiteSpace(a.Label)) is { } chat)
            {
                return new ContentActionEntry(entry.Id, entry.DisplayName, chat);
            }
        }

        return null;
    }

    /// <summary>The open chat window of this action (a chat has one window), or null.</summary>
    public ContentActionSession? OpenChatWindow(string moduleId, string actionId)
    {
        lock (_lock)
        {
            return _chatWindows.FirstOrDefault(s => !s.IsDisposed
                && string.Equals(s.Action.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(s.Action.Action.Id, actionId, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// P3-3: the chat inside a tile (<see cref="ChatElement"/>): one per <paramref name="key"/> (the tile), kept while the
    /// app runs – also while the bar is closed and when the tile is drawn again – until it is idle
    /// (<see cref="ForgetIdleEmbedded"/>). Null when the module does not offer the action (any more).
    /// </summary>
    public ContentActionSession? GetEmbedded(string key, string moduleId, string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_lock)
        {
            if (_embedded.TryGetValue(key, out var existing) && !existing.IsDisposed
                && string.Equals(existing.Action.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.Action.Action.Id, actionId, StringComparison.Ordinal))
            {
                return existing;
            }
        }

        if (Find(moduleId, actionId) is not { } action)
        {
            return null;
        }

        var session = new ContentActionSession(this, action, ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Chat }, key);
        ContentActionSession? replaced;
        lock (_lock)
        {
            _embedded.TryGetValue(key, out replaced);
            _embedded[key] = session;
        }

        replaced?.Dispose();
        _log.Info(moduleId, $"Content action {actionId}: chat in a tile ready");
        return session;
    }

    /// <summary>Chats in tiles that have something to forget.</summary>
    public int EmbeddedWithContent
    {
        get
        {
            lock (_lock)
            {
                return _embedded.Values.Count(s => !s.IsDisposed && s.HasContent);
            }
        }
    }

    /// <summary>
    /// Forgets chats in tiles that were not used for the provider's idle time (the app checks once a minute while one
    /// has content). Returns how many were forgotten.
    /// </summary>
    public int ForgetIdleEmbedded(DateTimeOffset now)
    {
        List<ContentActionSession> idle;
        lock (_lock)
        {
            idle = [.. _embedded.Values.Where(s => !s.IsDisposed && s.HasContent && s.IsIdle(now))];
        }

        foreach (var session in idle)
        {
            session.Clear();
            _log.Info(session.Action.ModuleId, $"Content action {session.Action.Action.Id}: chat in a tile idle – forgotten");
        }

        return idle.Count;
    }

    /// <summary>Forgets every chat in a tile (exit).</summary>
    public void DisposeEmbedded()
    {
        List<ContentActionSession> all;
        lock (_lock)
        {
            all = [.. _embedded.Values];
            _embedded.Clear();
        }

        foreach (var session in all)
        {
            session.Dispose();
        }
    }

    internal void Forget(ContentActionSession session)
    {
        lock (_lock)
        {
            _chatWindows.Remove(session);
            if (session.EmbeddedKey is { } key && _embedded.TryGetValue(key, out var current) && ReferenceEquals(current, session))
            {
                _embedded.Remove(key);
            }
        }
    }

    /// <summary>Shows the list of actions for the content and starts the chosen one.</summary>
    public async Task<bool> ChooseAsync(string? callerModuleId, ContentItem content, ContentActionStart? start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        start ??= new ContentActionStart();
        var actions = GetActions(content.Kinds);
        if (Ui is not { } ui || actions.Count == 0)
        {
            return false;
        }

        var chosen = await ui.ChooseAsync(actions, content, start, cancellationToken).ConfigureAwait(false);
        return chosen is not null && Run(callerModuleId, chosen.ModuleId, chosen.Action.Id, content, start);
    }

    /// <summary>For the log: kinds and sizes, never content.</summary>
    public static string Describe(ContentItem content)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(content.Text))
        {
            parts.Add($"text {content.Text.Length} chars");
        }

        if (content.ImagePng is { Length: > 0 } png)
        {
            parts.Add($"image {png.Length / 1024} KB");
        }

        if (content.Files is { Count: > 0 } files)
        {
            parts.Add($"{files.Count} files");
        }

        return parts.Count == 0 ? "no content" : string.Join(", ", parts);
    }
}

