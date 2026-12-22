// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Diagnostics;
using System.Text;
using UeBar.Core.Agent;
using UeBar.Core.Logging;
using UeBar.Sdk;

namespace UeBar.Core.Modules;

/// <summary>Something attached to the next chat message (P3-3): a marked text, an image (PNG) or a file list (P3-3-Fix 1). Memory only.</summary>
public sealed record ChatAttachment
{
    private static int _next;

    private ChatAttachment(string? text, byte[]? png, string? title, IReadOnlyList<string>? files = null)
    {
        Id = Interlocked.Increment(ref _next);
        Text = text;
        Png = png;
        Title = title;
        Files = files;
    }

    /// <summary>P3-3-Fix 1: paths of files (only the paths).</summary>
    public IReadOnlyList<string>? Files { get; }

    public bool IsFiles => Files is { Count: > 0 } && !IsImage;

    public static ChatAttachment FromFiles(IReadOnlyList<string> files, string? title = null) => new(null, null, title, [.. files]);

    public int Id { get; }

    public string? Text { get; }

    public byte[]? Png { get; }

    /// <summary>Where it came from (window title, file name) – shown, never needed.</summary>
    public string? Title { get; }

    public bool IsImage => Png is { Length: > 0 };

    public static ChatAttachment FromText(string text, string? title = null) => new(text, null, title);

    public static ChatAttachment FromImage(byte[] png, string? title = null) => new(null, png, title);
}

/// <summary>Why an attachment was not taken (<see cref="ContentActionSession.Attach(ChatAttachment)"/>).</summary>
public enum AttachResult
{
    Added,
    Empty,
    TooLarge,
    TooMany,
    Closed,
}

/// <summary>Limits of attachments in a chat message (P3-3).</summary>
public static class ChatLimits
{
    /// <summary>One image may be at most this big (as PNG) – larger ones are scaled down by the app or refused.</summary>
    public const int MaxImageBytes = 5 * 1024 * 1024;

    /// <summary>Images per message.</summary>
    public const int MaxImages = 10;

    /// <summary>Marked texts attached to one message.</summary>
    public const int MaxTexts = 10;
}

/// <summary>State of a tool step (P3-4).</summary>
public enum ToolStepState
{
    /// <summary>Asks the user: "Run" / "Reject".</summary>
    Proposed,
    Approved,
    Rejected,
    Done,
    Failed,

    /// <summary>Runs right now (allowed or approved).</summary>
    Running,

    /// <summary>Done and undone again ("Undo").</summary>
    Undone,

    /// <summary>The limit of actions per message was reached.</summary>
    Stopped,
}

/// <summary>
/// A tool step in the chat history ("Turned on the light in the room") – P3-4: asked with "Run" / "Reject" and "always
/// allow", or run directly; done steps may have "Undo". <see cref="AfterTurn"/> = number of finished turns before it.
/// </summary>
public sealed record ChatToolStep(string Id, string Title, int AfterTurn)
{
    public string? Detail { get; init; }

    public ToolStepState State { get; init; } = ToolStepState.Proposed;

    /// <summary>Reads something (shown smaller) – or controls something.</summary>
    public AgentToolKind Kind { get; init; } = AgentToolKind.Control;

    /// <summary>The question offers "Always allow this action".</summary>
    public bool AllowAlways { get; init; }

    /// <summary>A done step that can be undone.</summary>
    public bool CanUndo { get; init; }

    /// <summary>"Undo" was tried and did not work.</summary>
    public bool UndoFailed { get; init; }

    /// <summary>
    /// Happened while the assistant answered turn <see cref="AfterTurn"/> (shown between its question and answer) – not a
    /// step proposed after the finished turns.
    /// </summary>
    public bool DuringTurn { get; init; }

    /// <summary>P3-5: a small preview of the step's picture (a screenshot of a tool).</summary>
    public byte[]? Image { get; init; }
}

/// <summary>
/// One conversation of a content action (P3-1), since P3-3 a chat: the content it started with, the turns so far, the
/// answer that is coming in, attachments for the next message (images, marked text) and quick actions of the same
/// plugin for them. Lives in memory only – <see cref="Clear"/> ("New chat") and <see cref="Dispose"/> (window closed,
/// idle) forget everything. Raises <see cref="Changed"/> on any thread.
/// </summary>
public sealed class ContentActionSession : IDisposable, IAgentToolChat
{
    private readonly ContentActionService _service;
    private readonly Lock _lock = new();
    private readonly List<ContentTurn> _turns = [];
    private readonly List<string?> _turnResults = [];
    private readonly List<ChatAttachment> _pending = [];
    private readonly List<ChatToolStep> _toolSteps = [];
    private readonly Dictionary<string, TaskCompletionSource<AgentToolDecision>> _decisions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<CancellationToken, Task<bool>>> _undos = new(StringComparer.Ordinal);
    private bool _toolContent;

    // P3-5: the images of the conversation with their IDs (img1 …) – the user's attachments and pictures of tools.
    private readonly List<AgentChatImage> _images = [];
    private readonly HashSet<byte[]> _registered = new(ReferenceEqualityComparer.Instance);
    private readonly StringBuilder _answer = new();
    private CancellationTokenSource? _running;
    private int _turnNumber;
    private string? _lastQuestion;
    private string? _lastActionId;
    private ContentItem? _lastAttachments;
    private string? _resultText;
    private bool _disposed;

    internal ContentActionSession(ContentActionService service, ContentActionEntry action, ContentItem content, ContentActionStart start, string? embeddedKey = null)
    {
        _service = service;
        Action = action;
        Content = content;
        Start = start;
        PasteTarget = start.PasteTarget;
        EmbeddedKey = embeddedKey;
        LastUsed = DateTimeOffset.UtcNow;

        // P4-1: a conversation starts with the role it was opened with, otherwise with the one chosen last.
        if (UsesRoles)
        {
            RoleKey = start.RoleKey is { Length: > 0 } key ? key : service.Roles.LastChosen(action.ModuleId)?.Key;
        }
    }

    public ContentActionEntry Action { get; }

    public ContentActionStart Start { get; }

    /// <summary>Where "Paste" goes – the window that was in front when the chat was opened or last brought up.</summary>
    public PasteTarget? PasteTarget { get; set; }

    /// <summary>Set for a chat inside a tile (<see cref="ChatElement"/>): its key; null = a window of its own.</summary>
    public string? EmbeddedKey { get; }

    /// <summary>A chat (the plugin's chat action) – one window per action, quick actions, attachments.</summary>
    public bool IsChat => Action.Action.IsChat;

    /// <summary>The content of the first turn (empty after <see cref="Clear"/>; in a chat it is what the first message had attached).</summary>
    public ContentItem Content { get; private set; }

    public IReadOnlyList<ContentTurn> Turns
    {
        get
        {
            lock (_lock)
            {
                return [.. _turns];
            }
        }
    }

    /// <summary>The question of the turn that runs or ran last.</summary>
    public string? CurrentQuestion
    {
        get
        {
            lock (_lock)
            {
                return _lastQuestion;
            }
        }
    }

    /// <summary>What the turn that runs or ran last had attached (in the first turn: <see cref="Content"/>).</summary>
    public ContentItem? CurrentAttachments
    {
        get
        {
            lock (_lock)
            {
                return _lastAttachments;
            }
        }
    }

    /// <summary>The action of the turn that runs or ran last when it is another than the conversation's (a quick action).</summary>
    public string? CurrentActionId
    {
        get
        {
            lock (_lock)
            {
                return _lastActionId;
            }
        }
    }

    /// <summary>The answer of the turn that runs or ran last (Markdown).</summary>
    public string CurrentAnswer
    {
        get
        {
            lock (_lock)
            {
                return _answer.ToString();
            }
        }
    }

    /// <summary>Attachments for the next message (P3-3).</summary>
    public IReadOnlyList<ChatAttachment> PendingAttachments
    {
        get
        {
            lock (_lock)
            {
                return [.. _pending];
            }
        }
    }

    /// <summary>Counts every change of the tool steps – the view redraws them only then.</summary>
    public int ToolStepsVersion { get; private set; }

    /// <summary>Tool steps in the history (P3-4).</summary>
    public IReadOnlyList<ChatToolStep> ToolSteps
    {
        get
        {
            lock (_lock)
            {
                return [.. _toolSteps];
            }
        }
    }

    public string? Status { get; private set; }

    public string? Error { get; private set; }

    public bool IsRunning { get; private set; }

    /// <summary>A turn has run (or runs) – the window shows the answer area.</summary>
    public bool HasStarted { get; private set; }

    public IReadOnlyList<ResponseOption> Options { get; private set; } = [];

    public string? SelectedOption { get; private set; }

    /// <summary>What "Copy", "Paste" and "Pin" use for the current answer; the whole answer if the provider set nothing.</summary>
    public string ResultText
    {
        get
        {
            lock (_lock)
            {
                return _resultText ?? _answer.ToString();
            }
        }
    }

    /// <summary>P3-3: "Copy", "Paste" and "Pin" of an earlier answer (index in <see cref="Turns"/>).</summary>
    public string ResultTextOf(int turn)
    {
        lock (_lock)
        {
            return turn >= 0 && turn < _turns.Count ? _turnResults[turn] ?? _turns[turn].Answer : "";
        }
    }

    public DateTimeOffset LastUsed { get; private set; }

    /// <summary>How long the provider keeps a conversation without use.</summary>
    public TimeSpan IdleTimeout
    {
        get
        {
            if (_service.Registry.Find(Action.ModuleId)?.Module is not IContentActionProvider provider)
            {
                return TimeSpan.FromMinutes(15);
            }

            var read = _service.Registry.Invoke(Action.ModuleId, "Read conversation timeout", _ => provider.ConversationIdleTimeout);
            return read.Succeeded && read.Value > TimeSpan.Zero ? read.Value : TimeSpan.FromMinutes(15);
        }
    }

    /// <summary>Has anything that would be forgotten (turns, an answer, attachments, content).</summary>
    public bool HasContent
    {
        get
        {
            lock (_lock)
            {
                return _turns.Count > 0 || _answer.Length > 0 || _pending.Count > 0 || !Content.IsEmpty || _lastQuestion is not null || _toolSteps.Count > 0;
            }
        }
    }

    public bool IsDisposed => _disposed;

    /// <summary>Something changed – re-read the properties. Any thread.</summary>
    public event EventHandler? Changed;

    // ------------------------------------------------------------------ role (P4-1)

    /// <summary>The role of this conversation (<see cref="AssistantRoleEntry.Key"/>); null = none. Kept by "New chat".</summary>
    public string? RoleKey { get; private set; }

    /// <summary>The role's name – its key's last part until the list was read once.</summary>
    public string? RoleName => RoleKey is not { } key ? null
        : _service.Roles.KnownName(key) ?? (AssistantRoleService.TryParse(key, out _, out var role) ? role : key);

    /// <summary>Can this conversation have a role (a chat, or an action that answers in the chosen one)?</summary>
    public bool UsesRoles => Action.Action.IsChat || Action.Action.UsesRole && Action.Action.RoleKey is null;

    /// <summary>Show the selector: the conversation can have a role and a plugin offers some (or one is chosen).</summary>
    public bool OffersRoles => UsesRoles && (RoleKey is not null || _service.Roles.HasProviders);

    /// <summary>The roles for the selector – reads the plugins' folders, off the caller's thread.</summary>
    public Task<IReadOnlyList<AssistantRoleEntry>> GetRolesAsync(CancellationToken cancellationToken = default) => _service.Roles.GetRolesAsync(cancellationToken);

    /// <summary>The user chose a role (null = none): from the next message on, and for new conversations.</summary>
    public void ChooseRole(AssistantRoleEntry? role)
    {
        _service.Roles.Remember(Action.ModuleId, role);
        UseRole(role?.Key);
    }

    /// <summary>Sets the role of this conversation only (e.g. a quick command).</summary>
    public void UseRole(string? key)
    {
        if (!UsesRoles || string.Equals(RoleKey, key, StringComparison.Ordinal))
        {
            return;
        }

        RoleKey = key;
        _service.Log.Info(Action.ModuleId, $"Content action {Action.Action.Id}: {(key is null ? "no role" : "role chosen")}");
        Touch();
        Raise();
    }

    /// <summary>The role of a turn: the action's fixed one, otherwise the conversation's when the action uses it.</summary>
    private string? RoleOfTurn(string actionId)
    {
        var action = actionId == Action.Action.Id ? Action.Action : _service.Find(Action.ModuleId, actionId)?.Action;
        return action is null ? null
            : action.RoleKey is { Length: > 0 } fixedRole ? fixedRole
            : action.UsesRole ? RoleKey : null;
    }

    // ------------------------------------------------------------------ attachments (P3-3)

    /// <summary>Attaches something to the next message. Images must be PNG of at most <see cref="ChatLimits.MaxImageBytes"/>.</summary>
    public AttachResult Attach(ChatAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        AttachResult result;
        lock (_lock)
        {
            result = _disposed ? AttachResult.Closed
                : attachment.IsImage ? attachment.Png!.Length > ChatLimits.MaxImageBytes ? AttachResult.TooLarge
                    : _pending.Count(a => a.IsImage) >= ChatLimits.MaxImages ? AttachResult.TooMany : AttachResult.Added
                : attachment.IsFiles ? AttachResult.Added
                : string.IsNullOrWhiteSpace(attachment.Text) ? AttachResult.Empty
                : _pending.Count(a => !a.IsImage) >= ChatLimits.MaxTexts ? AttachResult.TooMany : AttachResult.Added;
            if (result == AttachResult.Added)
            {
                _pending.Add(attachment);
            }
        }

        if (result == AttachResult.Added)
        {
            Touch();
            Raise();
        }

        return result;
    }

    /// <summary>Attaches the content's text and images (e.g. the marked text of Win+Alt+C).</summary>
    public AttachResult Attach(ContentItem content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var result = AttachResult.Empty;
        if (!string.IsNullOrWhiteSpace(content.Text))
        {
            result = Attach(ChatAttachment.FromText(content.Text, content.SourceTitle));
        }

        foreach (var png in content.AllImages)
        {
            var image = Attach(ChatAttachment.FromImage(png, content.SourceTitle));
            result = result == AttachResult.Added ? result : image;
        }

        if (content.Files is { Count: > 0 } files)
        {
            var list = Attach(ChatAttachment.FromFiles(files, content.SourceTitle));
            result = result == AttachResult.Added ? result : list;
        }

        return result;
    }

    /// <summary>The ✕ of an attachment.</summary>
    public void RemoveAttachment(int id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _pending.RemoveAll(a => a.Id == id) > 0;
        }

        if (removed)
        {
            Touch();
            Raise();
        }
    }

    /// <summary>
    /// The content quick actions work on: the attachments for the next message, otherwise what was attached last
    /// (the last turn's attachments, or the content the conversation started with).
    /// </summary>
    public ContentItem QuickActionContent
    {
        get
        {
            lock (_lock)
            {
                if (_pending.Count > 0)
                {
                    return Merge(_pending);
                }

                if (_lastAttachments is { IsEmpty: false } last)
                {
                    return last;
                }

                for (var i = _turns.Count - 1; i >= 0; i--)
                {
                    if (_turns[i].Attachments is { IsEmpty: false } earlier)
                    {
                        return earlier;
                    }
                }

                return Content;
            }
        }
    }

    /// <summary>P3-3: the actions of the same plugin for <see cref="QuickActionContent"/> (none without content). Never hands out content.</summary>
    public IReadOnlyList<ContentActionEntry> QuickActions()
    {
        var kinds = QuickActionContent.Kinds;
        return kinds == ContentKinds.None
            ? []
            : [.. _service.GetActions(kinds).Where(a => string.Equals(a.ModuleId, Action.ModuleId, StringComparison.OrdinalIgnoreCase) && !a.Action.IsChat)];
    }

    // ------------------------------------------------------------------ turns

    /// <summary>
    /// Starts a turn: the first one with the content, later ones as follow-ups with the turns so far. Attachments go
    /// with it. A running turn is cancelled first. Returns when the turn has finished.
    /// </summary>
    public Task SendAsync(string? question) => RunTurnAsync(question, null, replaceLast: false);

    /// <summary>P3-3: runs a quick action of the same plugin on <see cref="QuickActionContent"/> as the next turn.</summary>
    public Task RunQuickActionAsync(string actionId, string? question = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        if (_service.Find(Action.ModuleId, actionId) is not { } action || action.Action.IsChat)
        {
            Fail("module");
            return Task.CompletedTask;
        }

        // The content of the quick action is attached to its turn unless it is still pending anyway.
        var content = QuickActionContent;
        bool pending;
        lock (_lock)
        {
            pending = _pending.Count > 0;
        }

        return RunTurnAsync(question, action.Action.Id, replaceLast: false, pending ? null : content);
    }

    /// <summary>Runs the last turn again with another option (e.g. another model).</summary>
    public Task SelectOptionAsync(string optionId)
    {
        lock (_lock)
        {
            SelectedOption = optionId;
        }

        if (!HasStarted)
        {
            Raise();
            return Task.CompletedTask;
        }

        // The last turn is asked again and its answer replaced.
        string? question;
        string? actionId;
        lock (_lock)
        {
            question = _lastQuestion;
            actionId = _lastActionId;
        }

        return RunTurnAsync(question, actionId, replaceLast: true);
    }

    /// <summary>Stops the running turn (what came so far stays).</summary>
    public void Cancel()
    {
        lock (_lock)
        {
            _running?.Cancel();
        }
    }

    /// <summary>"New chat": forgets the content, the turns, the attachments and the answer.</summary>
    public void Clear()
    {
        Cancel();
        lock (_lock)
        {
            ForgetLocked();
            Error = null;
            Status = null;
            HasStarted = false;
        }

        LastUsed = DateTimeOffset.UtcNow;
        _service.Log.Info(Action.ModuleId, $"Content action {Action.Action.Id}: new chat");
        Raise();
    }

    /// <summary>Marks the conversation as used (typing counts as use).</summary>
    public void Touch() => LastUsed = DateTimeOffset.UtcNow;

    /// <summary>Unused for longer than the provider's idle time (and not answering).</summary>
    public bool IsIdle(DateTimeOffset now) => !IsRunning && now - LastUsed >= IdleTimeout;

    // ------------------------------------------------------------------ tool steps (P3-4)

    /// <summary>Adds a proposed tool step after the finished turns (asks "Run" / "Reject").</summary>
    public ChatToolStep AddToolStep(string title, string? detail = null)
    {
        var id = AddStepCore(title, AgentToolKind.Control, ask: true, allowAlways: false, duringTurn: false);
        lock (_lock)
        {
            SetStepLocked(id, s => s with { Detail = detail });
            return _toolSteps.First(s => s.Id == id);
        }
    }

    /// <summary>"Run" / "Reject" of a proposed step; <paramref name="always"/> = "Always allow this action".</summary>
    public bool ResolveToolStep(string id, bool approve, bool always = false)
    {
        TaskCompletionSource<AgentToolDecision>? waiting;
        lock (_lock)
        {
            var index = _toolSteps.FindIndex(s => s.Id == id && s.State == ToolStepState.Proposed);
            if (index < 0)
            {
                return false;
            }

            _toolSteps[index] = _toolSteps[index] with { State = approve ? ToolStepState.Approved : ToolStepState.Rejected, AllowAlways = false };
            ToolStepsVersion++;
            _decisions.Remove(id, out waiting);
        }

        waiting?.TrySetResult(new AgentToolDecision(approve, approve && always));
        Touch();
        Raise();
        return true;
    }

    /// <summary>"Undo" of a done step. False = not possible (any more) or it failed.</summary>
    public async Task<bool> UndoToolStepAsync(string id)
    {
        Func<CancellationToken, Task<bool>>? undo;
        lock (_lock)
        {
            if (!_undos.Remove(id, out undo))
            {
                return false;
            }

            SetStepLocked(id, s => s with { CanUndo = false });
        }

        Raise();
        bool ok;
        try
        {
            ok = await undo(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ok = false;
        }

        lock (_lock)
        {
            SetStepLocked(id, s => ok ? s with { State = ToolStepState.Undone } : s with { UndoFailed = true });
        }

        Touch();
        Raise();
        return ok;
    }

    /// <summary>
    /// P3-4: content of others is in the conversation – images or text the user attached (screenshot, marked text, pin,
    /// clipboard) or a tool result with content. While it is, every control action asks.
    /// </summary>
    public bool ContainsContent
    {
        get
        {
            lock (_lock)
            {
                return _toolContent
                    || !Content.IsEmpty
                    || _lastAttachments is { IsEmpty: false }
                    || _turns.Any(t => t.Attachments is { IsEmpty: false });
            }
        }
    }

    void IAgentToolChat.MarkContent()
    {
        lock (_lock)
        {
            _toolContent = true;
        }
    }

    /// <inheritdoc cref="IAgentToolChat.Images"/>
    public IReadOnlyList<AgentChatImage> Images
    {
        get
        {
            lock (_lock)
            {
                RegisterUserImagesLocked();
                return [.. _images];
            }
        }
    }

    string IAgentToolChat.RegisterImage(byte[] png, string origin)
    {
        lock (_lock)
        {
            RegisterUserImagesLocked(); // the user's images keep the lower numbers
            return AddImageLocked(png, origin);
        }
    }

    void IAgentToolChat.SetStepImage(string stepId, byte[] png)
    {
        lock (_lock)
        {
            SetStepLocked(stepId, s => s with { Image = png });
        }

        Raise();
    }

    /// <summary>The images the user attached, in the order of the messages – each gets its ID the first time.</summary>
    private void RegisterUserImagesLocked()
    {
        foreach (var image in Content.AllImages)
        {
            AddImageLocked(image, "attached by the user (message 1)");
        }

        for (var i = 1; i < _turns.Count; i++)
        {
            foreach (var image in _turns[i].Attachments?.AllImages ?? [])
            {
                AddImageLocked(image, $"attached by the user (message {i + 1})");
            }
        }

        foreach (var image in _lastAttachments?.AllImages ?? [])
        {
            AddImageLocked(image, $"attached by the user (message {_turns.Count + 1})");
        }
    }

    private string AddImageLocked(byte[] png, string origin)
    {
        if (!_registered.Add(png))
        {
            return _images.First(i => ReferenceEquals(i.Png, png)).Id;
        }

        var id = $"img{_images.Count + 1}";
        _images.Add(new AgentChatImage(id, origin, png));
        return id;
    }

    /// <inheritdoc cref="IAgentToolChat.AddStep"/>
    public string AddStep(string title, AgentToolKind kind, bool ask, bool allowAlways) => AddStepCore(title, kind, ask, allowAlways, duringTurn: true);

    private string AddStepCore(string title, AgentToolKind kind, bool ask, bool allowAlways, bool duringTurn)
    {
        var step = new ChatToolStep(Guid.NewGuid().ToString("N"), title, 0)
        {
            Kind = kind,
            AllowAlways = ask && allowAlways,
            State = ask ? ToolStepState.Proposed : ToolStepState.Running,
            DuringTurn = duringTurn,
        };
        lock (_lock)
        {
            step = step with { AfterTurn = _turns.Count };
            _toolSteps.Add(step);
            ToolStepsVersion++;
            if (ask)
            {
                _decisions[step.Id] = new TaskCompletionSource<AgentToolDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        Touch();
        Raise();
        return step.Id;
    }

    async Task<AgentToolDecision> IAgentToolChat.WaitForDecisionAsync(string stepId, CancellationToken cancellationToken)
    {
        TaskCompletionSource<AgentToolDecision>? waiting;
        lock (_lock)
        {
            _decisions.TryGetValue(stepId, out waiting);
        }

        if (waiting is null)
        {
            return new AgentToolDecision(false);
        }

        try
        {
            return await waiting.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The turn ended (stopped, new message, window closed) – an open question counts as rejected.
            lock (_lock)
            {
                _decisions.Remove(stepId);
                SetStepLocked(stepId, s => s.State == ToolStepState.Proposed ? s with { State = ToolStepState.Rejected } : s);
            }

            Raise();
            return new AgentToolDecision(false);
        }
    }

    void IAgentToolChat.FinishStep(string stepId, AgentStepOutcome outcome, string? detail, Func<CancellationToken, Task<bool>>? undo)
    {
        lock (_lock)
        {
            SetStepLocked(stepId, s => s with
            {
                State = outcome switch
                {
                    AgentStepOutcome.Running => ToolStepState.Running,
                    AgentStepOutcome.Done => ToolStepState.Done,
                    AgentStepOutcome.Rejected => ToolStepState.Rejected,
                    AgentStepOutcome.Stopped => ToolStepState.Stopped,
                    _ => ToolStepState.Failed,
                },
                Detail = detail ?? s.Detail,
                CanUndo = undo is not null,
                AllowAlways = outcome == AgentStepOutcome.Running ? false : s.AllowAlways,
            });
            if (undo is not null)
            {
                _undos[stepId] = undo;
            }
        }

        Raise();
    }

    private void SetStepLocked(string id, Func<ChatToolStep, ChatToolStep> change)
    {
        var index = _toolSteps.FindIndex(s => s.Id == id);
        if (index >= 0)
        {
            _toolSteps[index] = change(_toolSteps[index]);
            ToolStepsVersion++;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Cancel();
        lock (_lock)
        {
            _disposed = true;
            ForgetLocked();
        }

        _service.Forget(this);
        _service.Log.Info(Action.ModuleId, $"Content action {Action.Action.Id}: closed, conversation forgotten");
    }

    private void ForgetLocked()
    {
        _turns.Clear();
        _turnResults.Clear();
        _pending.Clear();
        _toolSteps.Clear();
        ToolStepsVersion++;
        foreach (var waiting in _decisions.Values)
        {
            waiting.TrySetResult(new AgentToolDecision(false));
        }

        _decisions.Clear();
        _undos.Clear();
        _toolContent = false;
        _images.Clear();
        _registered.Clear();
        _answer.Clear();
        _resultText = null;
        _lastQuestion = null;
        _lastActionId = null;
        _lastAttachments = null;
        Content = ContentItem.Empty;
        _turnNumber++;
    }

    private async Task RunTurnAsync(string? question, string? actionId, bool replaceLast, ContentItem? quickContent = null)
    {
        if (_disposed || _service.Registry.Find(Action.ModuleId) is not { IsAvailable: true } entry || entry.Module is not IContentActionProvider provider)
        {
            Fail(_disposed ? null : "module");
            return;
        }

        CancellationTokenSource cts;
        ContentActionRequest request;
        int turn;
        lock (_lock)
        {
            // A turn that is still running is finished as it is (its partial answer becomes history).
            if (IsRunning)
            {
                _running?.Cancel();
            }

            if (!replaceLast && HasStarted && (_answer.Length > 0 || _lastQuestion is not null))
            {
                FinishTurnLocked();
            }

            if (!replaceLast)
            {
                // P3-3: what is attached goes with this message; in the first turn it is the conversation's content.
                var attached = _pending.Count > 0 ? Merge(_pending) : quickContent;
                _pending.Clear();
                if (_turns.Count == 0 && Content.IsEmpty && attached is { IsEmpty: false })
                {
                    Content = attached;
                }

                _lastAttachments = _turns.Count == 0 ? (Content.IsEmpty ? null : Content) : attached is { IsEmpty: false } ? attached : null;
                _lastActionId = actionId is not null && actionId != Action.Action.Id ? actionId : null;
            }

            _running?.Dispose();
            _running = cts = new CancellationTokenSource();
            turn = ++_turnNumber;
            _answer.Clear();
            _resultText = null;
            if (!replaceLast)
            {
                _lastQuestion = string.IsNullOrWhiteSpace(question) ? null : question.Trim();
            }

            Error = null;
            Status = null;
            IsRunning = true;
            HasStarted = true;
            request = new ContentActionRequest(_lastActionId ?? Action.Action.Id, Content)
            {
                Question = _lastQuestion,
                History = [.. _turns],
                Attachments = _turns.Count == 0 ? null : _lastAttachments,
                OptionId = SelectedOption,
                Origin = Start.Origin,
                UiLanguage = _service.UiLanguage?.Invoke(),
            };
        }

        LastUsed = DateTimeOffset.UtcNow;
        Raise();
        var clock = Stopwatch.StartNew();

        // P4-1: the role's instructions and the material that fits this question – read before the assistant is asked.
        if (RoleOfTurn(request.ActionId) is { } roleKey)
        {
            var role = AssistantRoleService.TryParse(roleKey, out _, out var roleId)
                ? await _service.Roles.PrepareAsync(roleKey, new AssistantRoleTurn(roleId)
                {
                    Question = request.Question,
                    Text = (request.Attachments ?? (request.History.Count == 0 ? request.Content : null))?.Text,
                    PreviousQuestion = request.History.Select(t => t.Question).LastOrDefault(q => q is not null),
                }, cts.Token).ConfigureAwait(false)
                : null;
            lock (_lock)
            {
                if (turn != _turnNumber)
                {
                    return;
                }

                if (role is null)
                {
                    IsRunning = false;
                    Error = cts.IsCancellationRequested ? null : "role";
                }
                else if (role.Material is not null)
                {
                    _toolContent = true; // material counts as content: control actions ask from now on
                }
            }

            if (role is null)
            {
                Raise();
                return;
            }

            request = request with { Role = role };
        }

        var writer = new Writer(this, turn)
        {
            TurnToken = cts.Token,
            Provider = entry.Module,
            Scope = new AgentTurnScope(request.Role?.Key, request.Role?.Material?.Length ?? 0),
        };
        var result = await _service.Registry.InvokeAsync<bool>(
            entry.Id,
            $"Content action {request.ActionId}",
            async (_, ct) =>
            {
                await provider.RunContentActionAsync(request, writer, ct).ConfigureAwait(false);
                return true;
            },
            ContentActionService.TurnTimeout,
            reportFaults: false,
            cts.Token).ConfigureAwait(false);

        lock (_lock)
        {
            if (turn != _turnNumber)
            {
                return; // a newer turn (or "New chat") took over
            }

            IsRunning = false;
            Status = null;
            Error = result.Outcome switch
            {
                GuardOutcome.Success or GuardOutcome.Canceled => null,
                GuardOutcome.TimedOut => "timeout",
                _ => result.Exception?.Message is { Length: > 0 } message ? message : "error",
            };
        }

        LastUsed = DateTimeOffset.UtcNow;
        var attachedText = request.Attachments is { } a ? $", attached {ContentActionService.Describe(a)}" : "";
        _service.Log.Info(entry.Id, $"Content action {request.ActionId}: turn {(result.Outcome == GuardOutcome.Success ? "done" : result.Outcome.ToString().ToLowerInvariant())} in {clock.Elapsed.TotalSeconds:0.0} s ({Turns.Count} earlier turns{attachedText}{(request.Role is null ? "" : ", with a role")})");
        Raise();
    }

    /// <summary>Moves the current question and answer into the history.</summary>
    private void FinishTurnLocked()
    {
        if (_answer.Length > 0 || _lastQuestion is not null)
        {
            _turns.Add(new ContentTurn(_lastQuestion, _answer.ToString())
            {
                ActionId = _lastActionId ?? Action.Action.Id,
                Attachments = _turns.Count == 0 ? null : _lastAttachments,
            });
            _turnResults.Add(_resultText);
        }

        IsRunning = false;
    }

    /// <summary>Attachments as one content: texts one after another, every image.</summary>
    private static ContentItem Merge(IReadOnlyList<ChatAttachment> attachments)
    {
        var texts = attachments.Where(a => !a.IsImage && !string.IsNullOrWhiteSpace(a.Text)).Select(a => a.Text!.Trim()).ToList();
        var images = attachments.Where(a => a.IsImage).Select(a => a.Png!).ToList();
        var files = attachments.Where(a => a.IsFiles).SelectMany(a => a.Files!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var title = attachments.Select(a => a.Title).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        return new ContentItem
        {
            Text = texts.Count == 0 ? null : string.Join("\n\n", texts),
            ImagePng = images.Count > 0 ? images[0] : null,
            Images = images.Count > 1 ? images : null,
            Files = files.Count > 0 ? files : null,
            SourceTitle = title,
        };
    }

    private void Fail(string? reason)
    {
        if (reason is null)
        {
            return;
        }

        lock (_lock)
        {
            Error = reason;
            IsRunning = false;
        }

        Raise();
    }

    private void Raise()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _service.Log.Error(Action.ModuleId, "Answer window update failed", ex);
        }
    }

    /// <summary>The provider's pen – bound to one turn, ignored afterwards.</summary>
    private sealed class Writer(ContentActionSession session, int turn) : IContentResponse
    {
        private readonly Lock _toolsLock = new();
        private IAgentToolSession? _tools;
        private IAgentToolSession? _roleTools;
        private bool _toolsMade;
        private bool _roleToolsMade;

        public CancellationToken TurnToken { get; init; }

        public IModule? Provider { get; init; }

        /// <summary>P4-1: the turn's role and what of its limit is used.</summary>
        public AgentTurnScope Scope { get; init; } = new();

        /// <summary>P3-4: the tools for this turn – only an assistant plugin with tools on, made when it first asks.</summary>
        public IAgentToolSession? AgentTools
        {
            get
            {
                lock (_toolsLock)
                {
                    if (!_toolsMade)
                    {
                        _toolsMade = true;
                        if (Provider is IAgentToolUser && session._service.AgentTools is { } service)
                        {
                            _tools = service.CreateSession(session.Action.ModuleId, session, TurnToken, Scope);
                        }
                    }

                    return _tools;
                }
            }
        }

        /// <summary>P4-1: only the tools of the role, for actions that use no others; null when it has none.</summary>
        public IAgentToolSession? RoleTools
        {
            get
            {
                lock (_toolsLock)
                {
                    if (!_roleToolsMade)
                    {
                        _roleToolsMade = true;
                        if (Scope.RoleId is not null && Provider is IAgentToolUser && session._service.AgentTools is { } service
                            && service.CreateSession(session.Action.ModuleId, session, TurnToken, Scope, roleToolsOnly: true) is { Tools.Count: > 0 } tools)
                        {
                            _roleTools = tools;
                        }
                    }

                    return _roleTools;
                }
            }
        }

        private bool Current(Action change)
        {
            lock (session._lock)
            {
                if (session._disposed || turn != session._turnNumber || !session.IsRunning)
                {
                    return false;
                }

                change();
            }

            session.Raise();
            return true;
        }

        public void Append(string markdown)
        {
            if (!string.IsNullOrEmpty(markdown))
            {
                Current(() => session._answer.Append(markdown));
            }
        }

        public void SetText(string markdown) => Current(() =>
        {
            session._answer.Clear();
            session._answer.Append(markdown);
        });

        public void SetStatus(string? text) => Current(() => session.Status = string.IsNullOrWhiteSpace(text) ? null : text);

        public void SetOptions(IReadOnlyList<ResponseOption> options, string? selectedId) => Current(() =>
        {
            session.Options = [.. (options ?? []).Where(o => o is not null && !string.IsNullOrWhiteSpace(o.Id))];
            session.SelectedOption = selectedId;
        });

        public void SetResultText(string? text) => Current(() => session._resultText = text);
    }
}
