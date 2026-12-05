// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.Core.Layout;

/// <summary>A tab template of a running module (contract 1.9, <see cref="ITabTemplateProvider"/>).</summary>
public sealed record TabTemplateEntry(string ModuleId, string ModuleName, TabTemplate Template);

/// <summary>P3-3: tab templates of the running modules and adding one as a normal tab.</summary>
public static class TabTemplates
{
    /// <summary>Every usable template (with a name and at least one tile with a type), read through the module guard.</summary>
    public static IReadOnlyList<TabTemplateEntry> Collect(ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var result = new List<TabTemplateEntry>();
        foreach (var (entry, provider) in registry.GetCapabilities<ITabTemplateProvider>())
        {
            var read = registry.Invoke(entry.Id, "Read tab templates", _ => provider.TabTemplates);
            if (!read.Succeeded || read.Value is not { } templates)
            {
                continue;
            }

            foreach (var template in templates)
            {
                if (template is not null && !string.IsNullOrWhiteSpace(template.Id) && !string.IsNullOrWhiteSpace(template.Name)
                    && template.Tiles?.Any(t => t is not null && !string.IsNullOrWhiteSpace(t.Type)) == true)
                {
                    result.Add(new TabTemplateEntry(entry.Id, entry.DisplayName, template));
                }
            }
        }

        return result;
    }

    /// <summary>Adds the template as a new tab (tiles of this module, new IDs). Returns the tab ID.</summary>
    public static string Add(LayoutEditor editor, TabTemplateEntry entry, TabOrigin origin = TabOrigin.Base, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(entry);
        var tabId = editor.AddTab(entry.Template.Name, entry.Template.Icon, origin, index);
        foreach (var tile in entry.Template.Tiles.Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Type)))
        {
            var copy = LayoutLayers.Clone(tile);
            copy.Id = "";
            copy.Module = entry.ModuleId;
            editor.AddTile(tabId, copy);
        }

        return tabId;
    }
}
