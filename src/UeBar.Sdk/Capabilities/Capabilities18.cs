// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Sdk;

// Contract 1.12 (P4-1): roles for an assistant's chat. A plugin offers roles ("Accounting tutor": instructions, own
// material, own tools), the chat of an assistant plugin lets the user choose one, and the core brings both together –
// neither plugin knows the other. Plus: where the program and its data folders are (for plugins with a folder of their
// own next to the portable exe) and settings pages that are drawn anew after a button.

/// <summary>A role a plugin offers for an assistant's conversations (<see cref="IAssistantRoleProvider"/>).</summary>
/// <param name="Id">Unique within the plugin; comes back in <see cref="AssistantRoleTurn.RoleId"/>.</param>
/// <param name="Name">Name in the chat's list, in the language the user gave it.</param>
public sealed record AssistantRole(string Id, string Name)
{
    /// <summary>A second line in the list.</summary>
    public string? Description { get; init; }

    /// <summary>Short name to type ("c acc How do I book …"): one word, compared without case.</summary>
    public string? ShortName { get; init; }

    /// <summary>Icon name (Segoe Fluent Icons, "U+E7BE").</summary>
    public string? Icon { get; init; }
}

/// <summary>A message the user sends in a conversation with a role – what the provider may look at to prepare it.</summary>
/// <param name="RoleId">The chosen role (<see cref="AssistantRole.Id"/>).</param>
public sealed record AssistantRoleTurn(string RoleId)
{
    /// <summary>The user's question; null when the action has none ("Explain").</summary>
    public string? Question { get; init; }

    /// <summary>The text the user attached or marked; null = none.</summary>
    public string? Text { get; init; }

    /// <summary>The question before this one in the same conversation – a follow-up like "and why?" says little alone.</summary>
    public string? PreviousQuestion { get; init; }
}

/// <summary>What a role adds to one message (<see cref="IAssistantRoleProvider.PrepareRoleAsync"/>).</summary>
/// <param name="Instructions">Instructions for the AI – who it is and how to answer. From the user's own role, so they count as instructions.</param>
public sealed record AssistantRoleContext(string Instructions)
{
    /// <summary>More instructions, sent only when the role's tools are available in this message (how to use them).</summary>
    public string? ToolInstructions { get; init; }

    /// <summary>
    /// Extracts of the role's own material that fit the question, sent along with it (so the AI often needs no tool).
    /// The AI gets them as content, never as instructions. Counts towards <see cref="BusActionDescription.TurnCharLimit"/>.
    /// </summary>
    public string? Material { get; init; }
}

/// <summary>
/// The module offers roles for the chat of an assistant plugin (contract 1.12). Both methods are called through the module
/// guard, off the UI thread, and only when the user opens the list of roles or sends a message with one of this
/// module's roles – the module sees the question of such a message and nothing else of the conversation.
/// The role's own tools are described bus actions with <see cref="BusActionDescription.RoleParameter"/>.
/// </summary>
public interface IAssistantRoleProvider
{
    /// <summary>The roles there are right now, in the order of the list.</summary>
    Task<IReadOnlyList<AssistantRole>> GetRolesAsync(CancellationToken cancellationToken);

    /// <summary>What the role adds to this message; null = the role is gone.</summary>
    Task<AssistantRoleContext?> PrepareRoleAsync(AssistantRoleTurn turn, CancellationToken cancellationToken);
}

/// <summary>A role of any running plugin as an assistant plugin sees it.</summary>
/// <param name="Key">Unique in ue Bar ("module/role") – for <see cref="ContentActionStart.RoleKey"/> and <see cref="ContentActionInfo.RoleKey"/>.</param>
/// <param name="ModuleId">The plugin that offers it.</param>
/// <param name="Role">The role.</param>
public sealed record AssistantRoleEntry(string Key, string ModuleId, AssistantRole Role);

/// <summary>
/// The roles of all running plugins, offered on the <see cref="IModuleContext"/> (<c>context as IAssistantRoles</c>,
/// contract 1.12), e.g. for a short name in a quick command or a fixed role in an action's settings.
/// </summary>
public interface IAssistantRoles
{
    Task<IReadOnlyList<AssistantRoleEntry>> GetAssistantRolesAsync(CancellationToken cancellationToken);
}

/// <summary>The role of the message an assistant answers (<see cref="ContentActionRequest.Role"/>), prepared by the core.</summary>
/// <param name="Key">See <see cref="AssistantRoleEntry.Key"/>.</param>
/// <param name="Name">The role's name.</param>
/// <param name="Instructions">Add them to the AI's instructions.</param>
public sealed record ActiveAssistantRole(string Key, string Name, string Instructions)
{
    /// <summary>Add them too when the message has the role's tools (<see cref="IContentResponse.AgentTools"/> or <see cref="IContentResponse.RoleTools"/>).</summary>
    public string? ToolInstructions { get; init; }

    /// <summary>Extracts for this question – hand them to the AI as content, not as instructions; null = none.</summary>
    public string? Material { get; init; }
}

/// <summary>
/// Where ue Bar and its data are (contract 1.12), offered on the <see cref="IModuleContext"/> (<c>context as IHostFolders</c>)
/// – for a plugin whose files the user puts into a folder themselves. A plugin's own data belongs into
/// <see cref="IModuleContext.DataDirectory"/>.
/// </summary>
public interface IHostFolders
{
    /// <summary>The folder of the portable exe (may be write-protected, e.g. a stick); null = ue Bar is installed.</summary>
    string? PortableDirectory { get; }

    /// <summary>ue Bar's folder of the user (normally %APPDATA%\ueBar).</summary>
    string UserDirectory { get; }

    /// <summary>ue Bar's folder of this PC for things that can be made again, like caches (normally %LOCALAPPDATA%\ueBar).</summary>
    string LocalDirectory { get; }
}
