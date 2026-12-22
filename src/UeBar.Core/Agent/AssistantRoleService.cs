// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Collections.Concurrent;
using UeBar.Core.Logging;
using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.Core.Agent;

/// <summary>
/// The roles of all running plugins (P4-1, contract 1.12): the list for the chat, and what a role adds to one message.
/// Nothing is read while idle – only when the user opens the list or sends a message with a role. The log says that a
/// role was used and how long it took, never its name, the question or its material.
/// </summary>
public sealed class AssistantRoleService
{
    /// <summary>Reading the list (folders of the user, maybe a slow stick).</summary>
    public static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Preparing a message – the first one after the files changed may build an index.</summary>
    public static readonly TimeSpan PrepareTimeout = TimeSpan.FromSeconds(45);

    private readonly ModuleRegistry _registry;
    private readonly IUeLogger _log;
    private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AssistantRoleEntry> _lastChosen = new(StringComparer.OrdinalIgnoreCase);

    public AssistantRoleService(ModuleRegistry registry, IUeLogger log)
    {
        _registry = registry;
        _log = log;
    }

    public static string KeyOf(string moduleId, string roleId) => $"{moduleId}/{roleId}";

    /// <summary>"module/role" – a role ID may contain further slashes.</summary>
    public static bool TryParse(string? key, out string moduleId, out string roleId)
    {
        var slash = key?.IndexOf('/', StringComparison.Ordinal) ?? -1;
        moduleId = slash > 0 ? key![..slash] : "";
        roleId = slash > 0 ? key![(slash + 1)..] : "";
        return moduleId.Length > 0 && roleId.Length > 0;
    }

    /// <summary>Does any running plugin offer roles? Without one the chat shows no selector.</summary>
    public bool HasProviders => _registry.GetCapabilities<IAssistantRoleProvider>().Count > 0;

    /// <summary>The roles right now, in the order of the plugins and their lists. Off the caller's thread.</summary>
    public async Task<IReadOnlyList<AssistantRoleEntry>> GetRolesAsync(CancellationToken cancellationToken)
    {
        var result = new List<AssistantRoleEntry>();
        foreach (var (entry, provider) in _registry.GetCapabilities<IAssistantRoleProvider>())
        {
            var read = await _registry.InvokeAsync(entry.Id, "Read roles", (_, ct) => provider.GetRolesAsync(ct), ListTimeout, reportFaults: false, cancellationToken).ConfigureAwait(false);
            foreach (var role in read.Succeeded ? read.Value ?? [] : [])
            {
                if (role is null || string.IsNullOrWhiteSpace(role.Id) || string.IsNullOrWhiteSpace(role.Name))
                {
                    continue;
                }

                var key = KeyOf(entry.Id, role.Id);
                if (result.Any(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                _names[key] = role.Name;
                result.Add(new AssistantRoleEntry(key, entry.Id, role));
            }
        }

        return result;
    }

    /// <summary>The name last read for a role; null = not read yet.</summary>
    public string? KnownName(string? key) => key is not null && _names.TryGetValue(key, out var name) ? name : null;

    /// <summary>
    /// What the role adds to a message; null = the role is gone (its plugin stopped, its folder or stick is missing) or it
    /// could not be prepared.
    /// </summary>
    public async Task<ActiveAssistantRole?> PrepareAsync(string key, AssistantRoleTurn turn, CancellationToken cancellationToken)
    {
        if (!TryParse(key, out var moduleId, out _) || _registry.Find(moduleId) is not { IsAvailable: true } entry || entry.Module is not IAssistantRoleProvider provider)
        {
            return null;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (KnownName(key) is null)
        {
            await GetRolesAsync(cancellationToken).ConfigureAwait(false);
        }

        var made = await _registry.InvokeAsync(entry.Id, "Prepare role", (_, ct) => provider.PrepareRoleAsync(turn, ct), PrepareTimeout, reportFaults: false, cancellationToken).ConfigureAwait(false);
        if (!made.Succeeded || made.Value is not { } context)
        {
            if (made.Outcome != GuardOutcome.Canceled)
            {
                _log.Info(moduleId, $"Role could not be prepared ({(made.Succeeded ? "gone" : made.Outcome.ToString().ToLowerInvariant())}) after {clock.ElapsedMilliseconds} ms");
            }

            return null;
        }

        _log.Info(moduleId, $"Role prepared: {context.Instructions.Length} chars of instructions, {context.Material?.Length ?? 0} chars of material in {clock.ElapsedMilliseconds} ms");
        return new ActiveAssistantRole(key, KnownName(key) ?? turn.RoleId, context.Instructions)
        {
            ToolInstructions = string.IsNullOrWhiteSpace(context.ToolInstructions) ? null : context.ToolInstructions,
            Material = string.IsNullOrWhiteSpace(context.Material) ? null : context.Material,
        };
    }

    // ------------------------------------------------------------------ the last choice

    /// <summary>
    /// The role the user chose last in a chat of this assistant – new conversations start with it until ue Bar ends
    /// (memory only). Null = none.
    /// </summary>
    public AssistantRoleEntry? LastChosen(string assistantId) => _lastChosen.TryGetValue(assistantId, out var role) ? role : null;

    internal void Remember(string assistantId, AssistantRoleEntry? role)
    {
        if (role is null)
        {
            _lastChosen.TryRemove(assistantId, out _);
        }
        else
        {
            _names[role.Key] = role.Role.Name;
            _lastChosen[assistantId] = role;
        }
    }
}

/// <summary>
/// What the tools of one turn know about its role (P4-1): which role's tools are offered, and how many characters of
/// limited results (<see cref="BusActionDescription.TurnCharLimit"/>) went to the AI already.
/// </summary>
public sealed class AgentTurnScope
{
    private readonly Lock _lock = new();
    private int _used;

    public AgentTurnScope(string? roleKey = null, int usedChars = 0)
    {
        if (AssistantRoleService.TryParse(roleKey, out var module, out var role))
        {
            RoleModuleId = module;
            RoleId = role;
        }

        _used = usedChars;
    }

    public string? RoleModuleId { get; }

    public string? RoleId { get; }

    public int UsedChars
    {
        get
        {
            lock (_lock)
            {
                return _used;
            }
        }
    }

    /// <summary>Is this action offered? Role tools only for a role of their own plugin.</summary>
    public bool Offers(Bus.DescribedAction action) =>
        action.Description.RoleParameter is null || IsRoleTool(action);

    /// <summary>A tool of the chosen role's plugin.</summary>
    public bool IsRoleTool(Bus.DescribedAction action) =>
        action.Description.RoleParameter is not null && RoleModuleId is not null && string.Equals(action.OwnerModuleId, RoleModuleId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Takes what is left of the limit for this text and counts it; the cut text and whether it was cut.</summary>
    internal (string Text, bool Cut) Take(string text, int limit)
    {
        lock (_lock)
        {
            var left = Math.Max(0, limit - _used);
            var cut = text.Length > left;
            var taken = cut ? text[..left] : text;
            _used += taken.Length;
            return (taken, cut);
        }
    }
}
