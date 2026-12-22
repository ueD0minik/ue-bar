// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using UeBar.Sdk;

namespace UeBar.Core.Modules;

/// <summary>Contract 1.12 (P4-1) on the module's context: the roles of all plugins, and where ue Bar and its data are.</summary>
internal sealed partial class ModuleContext : IAssistantRoles, IHostFolders
{
    public async Task<IReadOnlyList<AssistantRoleEntry>> GetAssistantRolesAsync(CancellationToken cancellationToken)
    {
        if (_host.ContentActions is not { } actions || Stopping.IsCancellationRequested)
        {
            return [];
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Stopping);
        return await actions.Roles.GetRolesAsync(linked.Token).ConfigureAwait(false);
    }

    public string? PortableDirectory => _host.PortableDirectory;

    public string UserDirectory => _dataRoot;

    public string LocalDirectory => _host.LocalDirectory ?? Path.Combine(_dataRoot, "local");
}
