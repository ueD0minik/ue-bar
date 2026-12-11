// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Controls;
using UeBar.App.Localization;
using UeBar.Core.Agent;
using UeBar.Core.Modules;
using UeBar.Sdk;
using static UeBar.App.Settings.SettingsUi;

namespace UeBar.App.Settings;

/// <summary>
/// Card "Tools" on the page of an AI assistant plugin (P3-4): all described actions of ue Bar and the plugins, grouped by
/// plugin, each with read/control and off / ask / always allow; private tools (clipboard history) as switches, default
/// off; "Tools completely off". Actions that are never allowed are shown, but can not be switched on. Generic: the page
/// knows no plugin by name.
/// </summary>
internal sealed partial class SettingsWindow
{
    private void AddAgentTools(StackPanel page, ModuleEntry consumer)
    {
        if (_host.AgentTools is not { } service || consumer.Module is not IAgentToolUser)
        {
            return;
        }

        var tools = service.ListTools(consumer.Id);
        var enabled = service.IsEnabled(consumer.Id);
        var rows = new List<UIElement>
        {
            Row(Loc.Get("Tools_Title"), Loc.F("Tools_Hint", consumer.DisplayName), null),
            SwitchRow(Loc.Get("Tools_AllOff"), Loc.Get("Tools_AllOff_Hint"), !enabled, off =>
            {
                service.SetEnabled(consumer.Id, !off);
                ShowPage(_currentPage);
            }),
        };

        var list = new StackPanel { IsEnabled = enabled, Opacity = enabled ? 1 : 0.5 };
        foreach (var entry in tools.Where(t => t.Action.Description.Private && !t.Forbidden))
        {
            var actionId = entry.Action.ActionId;
            var on = entry.Action.Description.Kind == AgentToolKind.Read ? AgentToolPolicy.Always : AgentToolPolicy.Ask;
            var row = SwitchRow(service.LabelOf(entry.Action.Description, actionId), Loc.Get("Tools_PrivateHint"), entry.Policy != AgentToolPolicy.Off, value =>
                service.SetPolicy(consumer.Id, actionId, value ? on : AgentToolPolicy.Off));
            row.Margin = new Thickness(0, 4, 0, 8);
            list.Children.Add(row);
        }

        if (tools.Count == 0)
        {
            list.Children.Add(Hint(Loc.Get("Tools_None")));
        }

        foreach (var group in tools.Where(t => !t.Action.Description.Private || t.Forbidden)
                     .GroupBy(t => t.Action.OwnerModuleId, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => DisplayNameOf(g.Key), StringComparer.CurrentCultureIgnoreCase))
        {
            var groupPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var entry in group.OrderBy(t => t.Action.Description.Kind).ThenBy(t => service.LabelOf(t.Action.Description, t.Action.ActionId), StringComparer.CurrentCultureIgnoreCase))
            {
                groupPanel.Children.Add(ToolRow(service, consumer.Id, entry));
            }

            // P3-5 (contract 1.11): a plugin's note on its tools (e.g. why it offers fewer devices than usual).
            var note = _host.Registry.Invoke(group.Key, "Read tool note", m => (m as IAgentToolNote)?.AgentToolNote) is { Succeeded: true } read ? read.Value : null;
            list.Children.Add(Row(DisplayNameOf(group.Key), note, groupPanel, controlBelow: true));
        }

        rows.Add(list);
        page.Children.Add(Card([.. rows]));
    }

    private static FrameworkElement ToolRow(AgentToolService service, string consumerId, AgentToolEntry entry)
    {
        var description = entry.Action.Description;
        var kind = Loc.Get(description.Kind == AgentToolKind.Read ? "Tools_Read" : "Tools_Control");
        var detail = entry.Forbidden ? $"{kind} · {Loc.Get("Tools_Never")}" : $"{kind} · {description.Summary}";
        FrameworkElement control;
        if (entry.Forbidden)
        {
            control = new TextBlock { Text = Loc.Get("Tools_Off"), FontSize = 13, Foreground = Res("SubTextBrush") };
        }
        else
        {
            var actionId = entry.Action.ActionId;
            control = Combo(
                [
                    (Loc.Get("Tools_Off"), AgentToolPolicy.Off),
                    (Loc.Get("Tools_Ask"), AgentToolPolicy.Ask),
                    (Loc.Get("Tools_Always"), AgentToolPolicy.Always),
                ],
                entry.Policy,
                policy => service.SetPolicy(consumerId, actionId, policy),
                width: 170);
            System.Windows.Automation.AutomationProperties.SetName(control, service.LabelOf(description, actionId));
        }

        var row = Row(service.LabelOf(description, entry.Action.ActionId), detail, control);
        row.Margin = new Thickness(0, 4, 0, 4);
        return row;
    }
}
