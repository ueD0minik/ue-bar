// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using UeBar.Core.Layout;
using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.Core.Tests;

/// <summary>
/// Contract 1.9 (P3-3): a real chat – attachments (several images, a marked text) per message, quick actions of the same
/// plugin, one window per chat action, chats in tiles that live while the app runs and are forgotten when idle, tool
/// steps as a message type (no function yet), and tab templates.
/// </summary>
public sealed class Contract19Tests
{
    private static readonly byte[] Png1 = [137, 80, 78, 71, 1];
    private static readonly byte[] Png2 = [137, 80, 78, 71, 2];

    [Fact]
    public void Contract_is_1_9()
    {
        Assert.Equal(1, CoreApiVersion.Major);
        Assert.True(CoreApiVersion.Minor >= 9);
        Assert.True(CoreApiVersion.Supports(new Version(1, 9)));
        Assert.True(CoreApiVersion.Supports(new Version(1, 8)));
    }

    [Fact]
    public void Content_with_several_images_keeps_the_first_for_older_plugins()
    {
        var content = ContentItem.FromImages([Png1, Png2]);
        Assert.Same(Png1, content.ImagePng);
        Assert.Equal([Png1, Png2], content.AllImages);
        Assert.Equal(ContentKinds.Image, content.Kinds);
        Assert.Equal([Png1], ContentItem.FromImage(Png1).AllImages);
        Assert.Equal(ContentKinds.Image, new ContentItem { Images = [Png2] }.Kinds);
        Assert.Empty(ContentItem.Empty.AllImages);
    }

    [Fact]
    public async Task Attachments_go_with_the_next_message_the_first_as_content_later_ones_as_attachments()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();

        Assert.Equal(AttachResult.Added, chat.Attach(ChatAttachment.FromText("Markierter Absatz", "Word")));
        Assert.Equal(AttachResult.Added, chat.Attach(ChatAttachment.FromImage(Png1)));
        Assert.Equal(AttachResult.Added, chat.Attach(ChatAttachment.FromImage(Png2)));
        Assert.Empty(env.Provider.Requests); // nothing goes out before sending
        await chat.SendAsync("Was ist das?");

        var first = env.Provider.Requests[^1];
        Assert.Equal(("chat", "Was ist das?", "Markierter Absatz"), (first.ActionId, first.Question, first.Content.Text));
        Assert.Equal([Png1, Png2], first.Content.AllImages);
        Assert.Null(first.Attachments); // in the first turn it is the content (plugins of 1.8 see it)
        Assert.Empty(chat.PendingAttachments);

        chat.Attach(ChatAttachment.FromImage(Png2));
        await chat.SendAsync("Und das?");
        var second = env.Provider.Requests[^1];
        Assert.Equal([Png2], second.Attachments!.AllImages);
        Assert.Equal("Markierter Absatz", second.Content.Text); // the conversation's content stays
        var turn = Assert.Single(second.History);
        Assert.Null(turn.Attachments);

        await chat.SendAsync("Danke");
        var third = env.Provider.Requests[^1];
        Assert.Null(third.Attachments);
        Assert.Equal([Png2], third.History[1].Attachments!.AllImages);
    }

    [Fact]
    public async Task Attachments_have_limits_and_can_be_removed_before_sending()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        Assert.Equal(AttachResult.TooLarge, chat.Attach(ChatAttachment.FromImage(new byte[ChatLimits.MaxImageBytes + 1])));
        Assert.Equal(AttachResult.Added, chat.Attach(ChatAttachment.FromImage(new byte[ChatLimits.MaxImageBytes])));
        Assert.Equal(AttachResult.Empty, chat.Attach(ChatAttachment.FromText("   ")));
        for (var i = 1; i < ChatLimits.MaxImages; i++)
        {
            Assert.Equal(AttachResult.Added, chat.Attach(ChatAttachment.FromImage(Png1)));
        }

        Assert.Equal(AttachResult.TooMany, chat.Attach(ChatAttachment.FromImage(Png1)));
        var removed = chat.PendingAttachments[0];
        chat.RemoveAttachment(removed.Id);
        Assert.Equal(ChatLimits.MaxImages - 1, chat.PendingAttachments.Count);
        Assert.DoesNotContain(chat.PendingAttachments, a => a.Id == removed.Id);

        chat.Clear();
        Assert.Empty(chat.PendingAttachments);
        chat.Dispose();
        Assert.Equal(AttachResult.Closed, chat.Attach(ChatAttachment.FromImage(Png1)));
    }

    [Fact]
    public async Task Quick_actions_are_the_plugins_actions_for_what_was_attached_last()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        Assert.Empty(chat.QuickActions()); // nothing attached yet

        chat.Attach(ChatAttachment.FromImage(Png1));
        Assert.Equal(["answer", "ask"], chat.QuickActions().Select(a => a.Action.Id)); // image actions of the same plugin, no chat
        Assert.Empty(env.Provider.Requests);

        await chat.RunQuickActionAsync("answer");
        var request = env.Provider.Requests[^1];
        Assert.Equal("answer", request.ActionId);
        Assert.Equal([Png1], request.Content.AllImages);
        Assert.Equal("answer", chat.CurrentActionId);

        // Later the quick action works on what was attached last – sent with that turn again.
        Assert.Equal(["answer", "ask"], chat.QuickActions().Select(a => a.Action.Id));
        await chat.RunQuickActionAsync("ask", "Welche Farbe?");
        var again = env.Provider.Requests[^1];
        Assert.Equal(("ask", "Welche Farbe?"), (again.ActionId, again.Question));
        Assert.Equal([Png1], again.Attachments!.AllImages);
        Assert.Equal("answer", again.History[0].ActionId);

        chat.Attach(ChatAttachment.FromText("Ein Text"));
        Assert.Equal(["sum", "ask"], chat.QuickActions().Select(a => a.Action.Id));
    }

    [Fact]
    public async Task Every_answer_keeps_its_own_result_text()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        chat.Attach(ChatAttachment.FromText("eins"));
        await chat.RunQuickActionAsync("sum");
        chat.Attach(ChatAttachment.FromText("zwei"));
        await chat.RunQuickActionAsync("sum");
        await chat.SendAsync("Noch was?");

        Assert.Equal("eins", chat.ResultTextOf(0));
        Assert.Equal("zwei", chat.ResultTextOf(1));
        Assert.Equal("Chat-Antwort 3", chat.ResultText);
        Assert.Equal("", chat.ResultTextOf(7));
    }

    [Fact]
    public async Task A_chat_has_one_window_the_core_attaches_marked_text_and_brings_it_to_the_front()
    {
        await using var env = await Env.StartAsync();
        var chat = env.Service.FindChat();
        Assert.Equal(("ai", "chat"), (chat!.ModuleId, chat.Action.Id));

        // Win+Alt+C without a marking: an empty chat, nothing sent.
        Assert.True(env.Service.Run(null, "ai", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Selection, AttachOnly = true }));
        var session = Assert.Single(env.Ui.Shown);
        Assert.True(session.IsChat);
        Assert.False(session.HasStarted);
        Assert.Empty(env.Provider.Requests);

        // Again with marked text: the same window, the text attached – not sent.
        var target = new PasteTarget(42) { Title = "Word" };
        Assert.True(env.Service.Run(null, "ai", "chat", new ContentItem { Text = "Markiert", SourceTitle = "Word" }, new ContentActionStart { Origin = ContentOrigin.Selection, AttachOnly = true, PasteTarget = target }));
        Assert.Single(env.Ui.Shown);
        Assert.Equal([session], env.Ui.Activated);
        Assert.Equal("Markiert", Assert.Single(session.PendingAttachments).Text);
        Assert.Same(target, session.PasteTarget);
        Assert.Empty(env.Provider.Requests);

        // Closed: the next one is a new window with the text attached right away.
        session.Dispose();
        Assert.Null(env.Service.OpenChatWindow("ai", "chat"));
        Assert.True(env.Service.Run(null, "ai", "chat", ContentItem.FromText("Neu"), new ContentActionStart { Origin = ContentOrigin.Selection, AttachOnly = true }));
        Assert.Equal(2, env.Ui.Shown.Count);
        Assert.Equal("Neu", Assert.Single(env.Ui.Shown[1].PendingAttachments).Text);
        Assert.True(env.Ui.Shown[1].Content.IsEmpty);
    }

    [Fact]
    public async Task Another_plugin_cannot_put_content_into_a_chat_but_the_plugin_itself_can()
    {
        await using var env = await Env.StartAsync();
        var other = (IContentActions)env.Caller.Context!;
        Assert.False(await other.RunContentActionAsync("ai", "chat", ContentItem.FromText("fremd"), new ContentActionStart { AttachOnly = true }, default));
        Assert.Empty(env.Ui.Shown);

        var own = (IContentActions)env.Provider.Context!;
        Assert.True(await own.RunContentActionAsync("ai", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Chat, Question = "Hallo" }, default));
        Assert.True(await Wait.UntilAsync(() => env.Provider.Requests.Count == 1));
        Assert.Equal(("chat", "Hallo"), (env.Provider.Requests[0].ActionId, env.Provider.Requests[0].Question));

        // The tile/quick command again: the open chat gets the question.
        Assert.True(await own.RunContentActionAsync("ai", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Chat, Question = "Noch eins" }, default));
        Assert.Single(env.Ui.Shown);
        Assert.True(await Wait.UntilAsync(() => env.Provider.Requests.Count == 2));
    }

    [Fact]
    public async Task A_chat_in_a_tile_lives_while_the_app_runs_and_is_forgotten_when_idle()
    {
        await using var env = await Env.StartAsync();
        var chat = env.Service.GetEmbedded("tile-1", "ai", "chat")!;
        Assert.Same(chat, env.Service.GetEmbedded("tile-1", "ai", "chat")); // drawn again: same conversation
        Assert.NotSame(chat, env.Service.GetEmbedded("tile-2", "ai", "chat"));
        Assert.Null(env.Service.GetEmbedded("tile-3", "ai", "nope"));
        Assert.Null(env.Service.OpenChatWindow("ai", "chat")); // not the chat window of Win+Alt+C
        Assert.Equal(0, env.Service.EmbeddedWithContent);

        chat.Attach(ChatAttachment.FromImage(Png1));
        await chat.SendAsync("Hallo Tab");
        Assert.Equal(1, env.Service.EmbeddedWithContent);
        Assert.Equal(0, env.Service.ForgetIdleEmbedded(DateTimeOffset.UtcNow.AddMinutes(6)));
        Assert.True(chat.HasStarted);

        Assert.Equal(1, env.Service.ForgetIdleEmbedded(DateTimeOffset.UtcNow.AddMinutes(8))); // provider: 7 min
        Assert.False(chat.HasContent);
        Assert.Empty(chat.Turns);
        Assert.Equal("", chat.CurrentAnswer);
        Assert.True(chat.Content.IsEmpty);
        Assert.Same(chat, env.Service.GetEmbedded("tile-1", "ai", "chat")); // empty again, still there
        Assert.All(env.Log.Entries, e => Assert.DoesNotContain("Hallo Tab", e.Message, StringComparison.Ordinal));

        env.Service.DisposeEmbedded();
        Assert.True(chat.IsDisposed);
    }

    [Fact]
    public async Task Tool_steps_are_shown_and_can_only_be_confirmed_or_rejected_once()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        await chat.SendAsync("Licht an?");
        var step = chat.AddToolStep("Licht einschalten", "light.example");
        Assert.Equal((ToolStepState.Proposed, 0), (step.State, step.AfterTurn));
        Assert.True(chat.ResolveToolStep(step.Id, approve: true));
        Assert.False(chat.ResolveToolStep(step.Id, approve: false));
        Assert.Equal(ToolStepState.Approved, Assert.Single(chat.ToolSteps).State);
        chat.Clear();
        Assert.Empty(chat.ToolSteps);
    }

    [Fact]
    public async Task Tab_templates_are_read_through_the_guard_and_become_normal_tabs()
    {
        await using var env = await Env.StartAsync();
        env.Provider.Templates =
        [
            new TabTemplate("claude", "Claude") { Icon = "U+E8BD", Tiles = [new TileConfig { Type = "ai.chatpanel", Size = new TileSize(6, 4), Id = "fixed" }] },
            new TabTemplate("empty", "Leer"), // no tiles – left out
            new TabTemplate("", "Ohne ID") { Tiles = [new TileConfig { Type = "ai.x" }] },
        ];
        var templates = TabTemplates.Collect(env.Registry);
        var entry = Assert.Single(templates);
        Assert.Equal(("ai", "claude"), (entry.ModuleId, entry.Template.Id));

        var editor = new LayoutEditor(new LayoutDocument(), new DeviceLayout());
        var first = TabTemplates.Add(editor, entry);
        var second = TabTemplates.Add(editor, entry);
        var tab = editor.FindTab(first)!;
        Assert.Equal(("Claude", "U+E8BD"), (tab.Name, tab.Icon));
        var tile = Assert.Single(tab.Tiles);
        Assert.Equal(("ai", "ai.chatpanel", "6x4"), (tile.Module, tile.Type, tile.Size.ToString()));
        Assert.NotEqual("fixed", tile.Id);
        Assert.NotEqual(tile.Id, Assert.Single(editor.FindTab(second)!.Tiles).Id); // every tile gets its own ID
        Assert.Equal(new TileSize(6, 4), entry.Template.Tiles[0].Size); // the template stays as it was

        env.Provider.Templates = null; // a broken list: skipped, the guard handles the module (SPEC 4.6)
        Assert.Empty(TabTemplates.Collect(env.Registry));
    }

    // ------------------------------------------------------------------ support

    private sealed class Env : IAsyncDisposable
    {
        private readonly TestEnv _env = new();

        public ModuleRegistry Registry => _env.Registry;

        public ListLogger Log => _env.Log;

        public ContentActionService Service { get; private set; } = null!;

        public FakeUi Ui { get; } = new();

        public ChatProvider Provider { get; } = new("ai");

        public TestModule Caller { get; } = new("other");

        public static async Task<Env> StartAsync()
        {
            var env = new Env();
            env.Service = new ContentActionService(env.Registry, env.Log) { Ui = env.Ui };
            env.Registry.Host.ContentActions = env.Service;
            env.Registry.Register(env.Provider);
            env.Registry.Register(env.Caller);
            await env.Registry.StartAllAsync();
            return env;
        }

        public ContentActionSession OpenChat()
        {
            Assert.True(Service.Run(null, "ai", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Selection, AttachOnly = true }));
            return Ui.Shown[^1];
        }

        public ValueTask DisposeAsync() => _env.DisposeAsync();
    }

    private sealed class FakeUi : IHostContentActionUi
    {
        public List<ContentActionSession> Shown { get; } = [];

        public List<ContentActionSession> Activated { get; } = [];

        public Task<ContentActionEntry?> ChooseAsync(IReadOnlyList<ContentActionEntry> actions, ContentItem content, ContentActionStart start, CancellationToken cancellationToken) =>
            Task.FromResult<ContentActionEntry?>(null);

        public void Show(ContentActionSession session) => Shown.Add(session);

        public void Activate(ContentActionSession session) => Activated.Add(session);
    }

    internal sealed class ChatProvider(string id) : IModule, IContentActionProvider, ITabTemplateProvider
    {
        private int _answers;

        public string Id => id;

        public string DisplayName => "AI";

        public string Icon => "U+E8BD";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public IModuleContext? Context { get; private set; }

        public List<ContentActionRequest> Requests { get; } = [];

        public IReadOnlyList<TabTemplate>? Templates { get; set; } = [];

        public IReadOnlyList<TabTemplate> TabTemplates => Templates ?? throw new InvalidOperationException("broken");

        public TimeSpan ConversationIdleTimeout => TimeSpan.FromMinutes(7);

        public IReadOnlyList<ContentActionInfo> ContentActions =>
        [
            new("answer", "Frage im Bild beantworten", ContentKinds.Image),
            new("sum", "Zusammenfassen", ContentKinds.Text),
            new("ask", "Fragen …", ContentKinds.Text | ContentKinds.Image) { AsksQuestion = true },
            new("chat", "Chat", ContentKinds.None) { IsChat = true, AsksQuestion = true },
        ];

        public Task StartAsync(IModuleContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RunContentActionAsync(ContentActionRequest request, IContentResponse response, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            var number = Interlocked.Increment(ref _answers);
            if (request.ActionId == "sum")
            {
                var text = (request.Attachments ?? request.Content).Text ?? "";
                response.Append($"Kurz: {text}");
                response.SetResultText(text);
            }
            else
            {
                response.Append($"Chat-Antwort {number}");
            }

            return Task.CompletedTask;
        }
    }
}
