// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Sdk;

// Contract 1.9 (P3-3): a real chat. The answer window of content actions becomes a chat window (history, several
// images, quick actions), the same chat can sit in a tile (ChatElement), and a plugin can offer whole tabs as templates
// (ITabTemplateProvider). New members of the 1.8 types: ContentItem.Images/AllImages/FromImages,
// ContentActionInfo.IsChat, ContentTurn.ActionId/Attachments, ContentActionRequest.Attachments,
// ContentActionStart.AttachOnly. Everything is optional – plugins built for an older contract run unchanged.

/// <summary>
/// Building block "chat" (SPEC 4.2, contract 1.9): the core draws its chat – history, input field, images, quick
/// actions – inside the tile and talks to the content action <see cref="ActionId"/> of the tile's module. The
/// conversation lives in memory while the app runs, is forgotten after the provider's
/// <see cref="IContentActionProvider.ConversationIdleTimeout"/> and is never stored. Nothing is drawn while the bar is
/// closed. Best in a big tile that is as wide as the grid (e.g. 6x4 – too wide tiles are cut to the grid).
/// </summary>
public sealed class ChatElement : TileElement
{
    /// <summary>The content action of the tile's module that answers (usually its chat action).</summary>
    public string ActionId { get; set => SetProperty(ref field, value); } = "";

    /// <summary>Text in the empty input field; null = the core's.</summary>
    public string? Placeholder { get; set => SetProperty(ref field, value); }
}

/// <summary>
/// A tab a plugin offers as a template (contract 1.9): in edit mode "New tab" lists it next to the empty tab, and
/// adding it creates a normal tab with these tiles – the user can change it like any other tab afterwards.
/// </summary>
/// <param name="Id">Unique within the module.</param>
/// <param name="Name">Name of the new tab and in the list, in the UI language.</param>
public sealed record TabTemplate(string Id, string Name)
{
    /// <summary>Icon name of the tab (Segoe Fluent Icons, e.g. "U+E8BD").</summary>
    public string? Icon { get; init; }

    /// <summary>A second line in the list.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// The tiles of the new tab: <see cref="TileConfig.Type"/> and <see cref="TileConfig.Size"/> (and optionally entities,
    /// options); the core sets <see cref="TileConfig.Module"/> to this module and gives every tile a new ID.
    /// </summary>
    public IReadOnlyList<TileConfig> Tiles { get; init; } = [];
}

/// <summary>The module offers tab templates (contract 1.9). Read when the list of new tabs opens.</summary>
public interface ITabTemplateProvider
{
    IReadOnlyList<TabTemplate> TabTemplates { get; }
}
