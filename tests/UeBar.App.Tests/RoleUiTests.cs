// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UeBar.App.ContentActions;
using UeBar.App.Localization;
using UeBar.App.Settings;
using UeBar.Core.Settings;
using UeBar.Sdk;

namespace UeBar.App.Tests;

/// <summary>P4-1: the role selector of the chat, and a settings page that shows a list read anew without leaving it.</summary>
public sealed class RoleUiTests
{
    private const string LongName = "A role with a really long name (that does not fit)";

    [Fact]
    public async Task The_chat_shows_the_selector_only_when_a_plugin_offers_roles_and_the_choice_stays()
    {
        await using var env = await ChatEnv.StartAsync();
        var chat = env.Service.GetEmbedded("roles", "ai", "chat")!;
        Assert.Null(Wpf.Run(() => new ChatView(chat, env.Ui, windowChrome: false).RoleShown));

        env.Registry.Register(new RolePlugin());
        await env.Registry.StartModuleAsync("roles");
        var roles = await chat.GetRolesAsync();

        var (before, items, after, again) = Wpf.Run(() =>
        {
            var view = new ChatView(chat, env.Ui, windowChrome: false);
            view.Update();
            var none = view.RoleShown;
            var menu = view.RoleMenu(roles);
            var entries = menu.Items.OfType<MenuItem>().ToList();
            Assert.True(entries[0].IsChecked); // "No role"
            entries[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            view.Update();
            var chosen = view.RoleShown;
            Assert.True(view.RoleMenu(roles).Items.OfType<MenuItem>().ElementAt(1).IsChecked);
            chat.Clear();
            view.Update();
            return (none, entries.Select(i => (string)i.Header).ToList(), chosen, view.RoleShown);
        });

        Assert.Equal(Loc.Get("Chat_RoleNone"), before);
        Assert.Equal([Loc.Get("Chat_RoleNoneItem"), "Tutor", "Coach", LongName], items);
        Assert.Equal(Loc.F("Chat_Role", "Tutor"), after);
        Assert.Equal(after, again); // "New chat" keeps it
        Assert.Equal("roles/tutor", chat.RoleKey);
    }

    [Fact]
    public async Task A_long_role_name_gives_way_to_the_new_chat_button_in_a_narrow_tile()
    {
        await using var env = await ChatEnv.StartAsync();
        env.Registry.Register(new RolePlugin());
        await env.Registry.StartModuleAsync("roles");
        var chat = env.Service.GetEmbedded("roles", "ai", "chat")!;
        chat.ChooseRole((await chat.GetRolesAsync()).Single(r => r.Role.Name == LongName));

        var (button, header) = Wpf.Run(() =>
        {
            var view = new ChatView(chat, env.Ui, windowChrome: false);
            view.Update();
            for (var i = 0; i < 2; i++)
            {
                view.Measure(new Size(220, 400));
                view.Arrange(new Rect(0, 0, 220, 400));
                view.UpdateLayout();
            }

            var last = Buttons(view).First(b => Equals(b.ToolTip, Loc.Get("Response_NewChat")));
            return (last.TranslatePoint(new Point(last.ActualWidth, 0), view).X, view.ActualWidth);
        });
        Assert.InRange(button, 1, header);
    }

    [Fact]
    public async Task A_button_of_a_settings_page_shows_the_new_list_in_place()
    {
        await using var env = await ChatEnv.StartAsync();
        var plugin = new RolePlugin();
        env.Registry.Register(plugin);
        await env.Registry.StartModuleAsync("roles");
        var path = Path.Combine(Environment.GetEnvironmentVariable("UEBAR_DATA_DIR")!, "refresh-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        var settings = new SettingsService(path, null, UeBar.Core.Logging.NullLogger.Instance);
        settings.Load();

        var page = Wpf.Run(() => new ModuleFieldEditor(env.Registry, settings, env.Log, env.Registry.Find("roles")!, plugin.SettingFields, null).Build());
        Assert.Equal(["Alpha"], Wpf.Run(() => Texts(page).Where(t => t is "Alpha" or "Beta").ToList()));

        plugin.Names = ["Alpha", "Beta"];
        Wpf.Run(() =>
        {
            Buttons(page).Single(b => Texts(b).Contains("Refresh")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            return 0;
        });

        // The same card, now with the new entry and the button's answer.
        Assert.True(await Wait.UntilAsync(() => Wpf.Run(() => Texts(page).Contains("Beta"))));
        Assert.Contains("2 found", Wpf.Run(() => Texts(page).ToList()));
        Assert.Single(Wpf.Run(() => Buttons(page).Where(b => Texts(b).Contains("Refresh")).ToList()));
    }

    private static IEnumerable<string> Texts(DependencyObject root) => Descendants(root).Select(d => d switch
    {
        TextBlock t => t.Text,
        ContentControl { Content: string s } => s,
        _ => "",
    }).Where(t => t.Length > 0);

    private static IEnumerable<Button> Buttons(DependencyObject root) => Descendants(root).OfType<Button>();

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var inner in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(Descendants))
        {
            yield return inner;
        }
    }

    private sealed class RolePlugin : IModule, IAssistantRoleProvider, IModuleSettings, IModuleSettingsActions
    {
        public IReadOnlyList<string> Names { get; set; } = ["Alpha"];

        public string Id => "roles";

        public string DisplayName => "Roles";

        public string Icon => "U+E7BE";

        public ModuleStatus Status => ModuleStatus.Connected;

        public event EventHandler<ModuleStatus>? StatusChanged { add { } remove { } }

        public IReadOnlyList<ITileType> TileTypes => [];

        public IReadOnlyList<SettingField> SettingFields =>
        [
            .. Names.Select(n => new SettingField("on" + n, n, SettingFieldKind.Toggle)),
            new("refresh", "", SettingFieldKind.Button) { ButtonText = "Refresh" },
        ];

        public Task StartAsync(IModuleContext context, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ApplySettingsAsync(ModuleSettingValues values, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string?> RunSettingsActionAsync(string key, CancellationToken cancellationToken) => Task.FromResult<string?>($"{Names.Count} found");

        public Task<IReadOnlyList<AssistantRole>> GetRolesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AssistantRole>>([new("tutor", "Tutor") { Description = "Explains", ShortName = "tu" }, new("coach", "Coach"), new("long", LongName)]);

        public Task<AssistantRoleContext?> PrepareRoleAsync(AssistantRoleTurn turn, CancellationToken cancellationToken) =>
            Task.FromResult<AssistantRoleContext?>(new("Be it."));
    }
}
