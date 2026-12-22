// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Text.Json.Nodes;
using UeBar.Core.Agent;
using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.Core.Tests;

/// <summary>P4-1, contract 1.12: roles of a plugin in the chat of an assistant plugin, with their own tools and material.</summary>
public sealed class Contract112Tests
{
    private const string Tutor = "lib/tutor";

    [Fact]
    public async Task A_role_brings_instructions_material_and_only_its_own_tools()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        Assert.True(chat.OffersRoles);
        Assert.Null(chat.RoleKey);

        // Without a role: no role tools, no material, the library hears nothing.
        await chat.SendAsync("Hallo");
        Assert.Null(env.Agent.Requests[0].Role);
        Assert.DoesNotContain(env.Agent.Tools[0], t => t.StartsWith("lib_", StringComparison.Ordinal));
        Assert.Empty(env.Library.Turns);

        var roles = await chat.GetRolesAsync();
        Assert.Equal([Tutor, "lib/other"], roles.Select(r => r.Key));
        chat.ChooseRole(roles[0]);
        Assert.Equal("Tutor", chat.RoleName);

        JsonNode? seen = null;
        AgentToolResult? read = null;
        env.Agent.Script = async (tools, _, ct) =>
        {
            var tool = tools!.Tools.Single(t => t.Name == "lib_read");
            seen = tool.InputSchema;

            // The AI tries to reach another role – the core puts in the chosen one.
            var refused = await tools.CallAsync("lib_read", new JsonObject { ["part"] = "1", ["role"] = "other" }, ct);
            Assert.True(refused.IsError);
            read = await tools.CallAsync("lib_read", new JsonObject { ["part"] = "1" }, ct);
        };
        await chat.SendAsync("Was ist eine Rückstellung?");

        var request = env.Agent.Requests[^1];
        Assert.Equal((Tutor, "Tutor", "Be the tutor.", "Use lib_read."), (request.Role!.Key, request.Role.Name, request.Role.Instructions, request.Role.ToolInstructions));
        Assert.Equal("Extract about: Was ist eine Rückstellung?", request.Role.Material);
        Assert.Equal(("tutor", "Hallo"), (env.Library.Turns[^1].RoleId, env.Library.Turns[^1].PreviousQuestion));
        Assert.DoesNotContain("role", seen!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(["tutor"], env.Library.ReadRoles);
        Assert.False(read!.IsError, read.Text);
        Assert.Contains("Zeile 1: Rückstellung\nZeile 2", read.Text, StringComparison.Ordinal); // plain text, umlauts and lines as they are
        Assert.True(((IAgentToolChat)chat).ContainsContent); // material is content: control actions ask

        // "New chat" keeps the role, a new conversation starts with it, "none" removes it.
        chat.Clear();
        Assert.Equal(Tutor, chat.RoleKey);
        Assert.Equal(Tutor, env.Service.GetEmbedded("tile", "agent", "chat")!.RoleKey);
        chat.ChooseRole(null);
        Assert.Null(env.Service.GetEmbedded("tile2", "agent", "chat")!.RoleKey);

        // The log knows that there was a role – not which, and nothing of its material.
        var log = string.Join('\n', env.Log.Entries.Select(e => e.Message));
        Assert.Contains("with a role", log, StringComparison.Ordinal);
        Assert.DoesNotContain("tutor", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Rückstellung", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Role_tools_stop_at_the_limit_per_message_and_the_material_counts()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        chat.UseRole(Tutor);
        env.Library.Material = new string('m', 60);
        env.Library.Text = new string('x', 100);
        var results = new List<AgentToolResult>();
        env.Agent.Script = async (tools, _, ct) =>
        {
            for (var i = 0; i < 3; i++)
            {
                results.Add(await tools!.CallAsync("lib_read", new JsonObject { ["part"] = "1" }, ct));
            }
        };

        await chat.SendAsync("?");
        Assert.Equal(100, results[0].Text.Count(c => c == 'x')); // limit 200 – 60 of material
        Assert.Equal(40, results[1].Text.Count(c => c == 'x'));
        Assert.Contains("limit of 200 characters", results[1].Text, StringComparison.Ordinal);
        Assert.True(results[2].IsError);
        Assert.Equal(2, env.Library.ReadRoles.Count);
        Assert.Equal(ToolStepState.Stopped, chat.ToolSteps[^1].State);

        results.Clear();
        await chat.SendAsync("again"); // the next message starts anew
        Assert.False(results[0].IsError);
    }

    [Fact]
    public async Task Actions_use_the_chosen_role_a_fixed_one_or_none()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        chat.ChooseRole((await chat.GetRolesAsync())[1]);
        var text = ContentItem.FromText("Ein Text");

        env.Service.Run(null, "agent", "answer", text, new ContentActionStart());
        await Until(env, 1);
        Assert.Equal("lib/other", env.Agent.Requests[^1].Role?.Key); // the one chosen last
        Assert.Equal(["lib_read"], env.Agent.RoleTools[^1]); // an action without tools can still have the role's

        env.Service.Run(null, "agent", "fixed", text, new ContentActionStart());
        await Until(env, 2);
        Assert.Equal(Tutor, env.Agent.Requests[^1].Role?.Key);

        env.Service.Run(null, "agent", "plain", text, new ContentActionStart());
        await Until(env, 3);
        Assert.Null(env.Agent.Requests[^1].Role);
        Assert.Null(env.Agent.RoleTools[^1]);

        // As a quick action inside the chat too; the chat's own role stays.
        await chat.RunQuickActionAsync("fixed", null);
        Assert.Equal(Tutor, env.Agent.Requests[^1].Role?.Key);
        Assert.Equal("lib/other", chat.RoleKey);
    }

    [Fact]
    public async Task Opening_the_chat_with_a_role_sets_it_there_only()
    {
        await using var env = await Env.StartAsync();
        Assert.True(env.Service.Run(null, "agent", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Chat, Question = "Hallo", RoleKey = Tutor }));
        await Until(env, 1);
        var chat = env.Ui.Shown[^1];
        Assert.Equal(Tutor, env.Agent.Requests[^1].Role?.Key);

        // The window is reused: another role from the next message on.
        env.Service.Run(null, "agent", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Chat, Question = "Und?", RoleKey = "lib/other" });
        await Until(env, 2);
        Assert.Equal("lib/other", chat.RoleKey);
        Assert.Equal("lib/other", env.Agent.Requests[^1].Role?.Key);
        Assert.Null(env.Service.GetEmbedded("tile", "agent", "chat")!.RoleKey);

        // An assistant plugin sees the roles of all plugins on its context.
        var roles = await ((IAssistantRoles)env.Agent.Context!).GetAssistantRolesAsync(default);
        Assert.Equal(["tu", null], roles.Select(r => r.Role.ShortName));
    }

    [Fact]
    public async Task A_role_that_is_gone_or_broken_is_an_error_not_an_answer_without_it()
    {
        await using var env = await Env.StartAsync();
        var chat = env.OpenChat();
        chat.UseRole("lib/deleted");
        await chat.SendAsync("?");
        Assert.Equal("role", chat.Error);
        Assert.False(chat.IsRunning);
        Assert.Empty(env.Agent.Requests);

        env.Library.Fail = true;
        chat.UseRole(Tutor);
        await chat.SendAsync("?");
        Assert.Equal("role", chat.Error);

        chat.UseRole("nobody/x");
        await chat.SendAsync("?");
        Assert.Equal("role", chat.Error);
        Assert.Equal(ModuleState.Connected, env.Library.Status.State);

        chat.ChooseRole(null);
        await chat.SendAsync("?");
        Assert.Null(chat.Error);
        Assert.Single(env.Agent.Requests);
    }

    [Fact]
    public async Task The_context_knows_the_folders()
    {
        await using var env = await Env.StartAsync();
        var folders = (IHostFolders)env.Agent.Context!;
        Assert.Null(folders.PortableDirectory);
        Assert.Equal(env.DataRoot, folders.UserDirectory);
        Assert.StartsWith(env.DataRoot, folders.LocalDirectory, StringComparison.Ordinal);
        env.Registry.Host.PortableDirectory = @"E:\ueBar";
        env.Registry.Host.LocalDirectory = @"C:\local";
        Assert.Equal((@"E:\ueBar", @"C:\local"), (folders.PortableDirectory, folders.LocalDirectory));
    }

    private static async Task Until(Env env, int requests) =>
        Assert.True(await Wait.UntilAsync(() => env.Agent.Requests.Count == requests && env.Ui.Shown.All(s => !s.IsRunning)));

    private sealed class Env : IAsyncDisposable
    {
        private readonly TestEnv _env = new(time: null);

        public ContentActionService Service { get; private set; } = null!;

        public ModuleRegistry Registry => _env.Registry;

        public ListLogger Log => _env.Log;

        public string DataRoot => _env.DataDirectory;

        public FakeUi Ui { get; } = new();

        public Assistant Agent { get; } = new();

        public LibraryModule Library { get; } = new();

        public static async Task<Env> StartAsync()
        {
            var env = new Env();
            env.Service = new ContentActionService(env.Registry, env.Log) { Ui = env.Ui };
            env.Service.AgentTools = new AgentToolService(env._env.Bus, new InMemoryAgentToolSettingsStore(), env.Log);
            env.Registry.Host.ContentActions = env.Service;
            env.Registry.Register(env.Agent);
            env.Registry.Register(env.Library);
            await env.Registry.StartAllAsync();
            return env;
        }

        public ContentActionSession OpenChat()
        {
            Assert.True(Service.Run(null, "agent", "chat", ContentItem.Empty, new ContentActionStart { Origin = ContentOrigin.Chat, AttachOnly = true }));
            return Ui.Shown[^1];
        }

        public ValueTask DisposeAsync() => _env.DisposeAsync();
    }

    private sealed class FakeUi : IHostContentActionUi
    {
        public List<ContentActionSession> Shown { get; } = [];

        public Task<ContentActionEntry?> ChooseAsync(IReadOnlyList<ContentActionEntry> actions, ContentItem content, ContentActionStart start, CancellationToken cancellationToken) =>
            Task.FromResult<ContentActionEntry?>(null);

        public void Show(ContentActionSession session) => Shown.Add(session);

        public void Activate(ContentActionSession session)
        {
        }
    }

    private abstract class FakeModule(string id) : IModule
    {
        public string Id => id;

        public string DisplayName => id;

        public string Icon => "U+E8BD";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public IModuleContext? Context { get; private set; }

        public virtual Task StartAsync(IModuleContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Assistant() : FakeModule("agent"), IContentActionProvider, IAgentToolUser
    {
        public Func<IAgentToolSession?, IContentResponse, CancellationToken, Task>? Script { get; set; }

        public List<ContentActionRequest> Requests { get; } = [];

        public List<IReadOnlyList<string>> Tools { get; } = [];

        public List<IReadOnlyList<string>?> RoleTools { get; } = [];

        public IReadOnlyList<ContentActionInfo> ContentActions =>
        [
            new("chat", "Chat", ContentKinds.None) { IsChat = true, UsesRole = true, AsksQuestion = true },
            new("answer", "Answer", ContentKinds.Text) { UsesRole = true },
            new("fixed", "Fixed", ContentKinds.Text) { RoleKey = Tutor },
            new("plain", "Plain", ContentKinds.Text),
        ];

        public async Task RunContentActionAsync(ContentActionRequest request, IContentResponse response, CancellationToken cancellationToken)
        {
            RoleTools.Add(response.RoleTools?.Tools.Select(t => t.Name).ToList());
            Tools.Add([.. response.AgentTools?.Tools.Select(t => t.Name) ?? []]);
            if (Script is { } script)
            {
                await script(response.AgentTools, response, cancellationToken);
            }

            response.Append("ok");
            Requests.Add(request);
        }
    }

    private sealed class LibraryModule() : FakeModule("lib"), IAssistantRoleProvider
    {
        public List<AssistantRoleTurn> Turns { get; } = [];

        public List<string> ReadRoles { get; } = [];

        public string? Material { get; set; }

        public string Text { get; set; } = "Zeile 1: Rückstellung\nZeile 2";

        public bool Fail { get; set; }

        public override Task StartAsync(IModuleContext context, CancellationToken cancellationToken)
        {
            context.Bus.PublishDescribedAction("lib.read", (call, _) =>
            {
                ReadRoles.Add(call.Arguments!["role"]!.GetValue<string>());
                return Task.FromResult<JsonNode?>(JsonValue.Create(Text));
            }, new BusActionDescription("Read the material", AgentToolKind.Read)
            {
                Parameters = [new("part", AgentParameterType.String, "Part") { Required = true }],
                RoleParameter = "role",
                ReturnsContent = true,
                TurnCharLimit = 200,
            });
            return base.StartAsync(context, cancellationToken);
        }

        public Task<IReadOnlyList<AssistantRole>> GetRolesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AssistantRole>>([new("tutor", "Tutor") { ShortName = "tu" }, new("other", "Other"), new("tutor", "Twice")]);

        public Task<AssistantRoleContext?> PrepareRoleAsync(AssistantRoleTurn turn, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new IOException("the stick is gone");
            }

            Turns.Add(turn);
            return Task.FromResult(turn.RoleId == "deleted" ? null : new AssistantRoleContext($"Be the {turn.RoleId}.")
            {
                ToolInstructions = "Use lib_read.",
                Material = Material ?? "Extract about: " + turn.Question,
            });
        }
    }
}
