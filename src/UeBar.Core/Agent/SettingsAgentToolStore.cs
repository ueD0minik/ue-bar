// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using UeBar.Core.Settings;

namespace UeBar.Core.Agent;

/// <summary>The tool policies as section "agentTools" of settings.json (P3-4).</summary>
public sealed class SettingsAgentToolStore(SettingsService settings) : IAgentToolSettingsStore
{
    public const string Section = "agentTools";

    public AgentToolSettings Load()
    {
        var loaded = settings.GetSection<AgentToolSettings>(Section);
        var result = new AgentToolSettings();
        foreach (var (consumer, value) in loaded.Consumers)
        {
            var copy = new AgentConsumerSettings { Enabled = value.Enabled };
            foreach (var (id, policy) in value.Tools ?? [])
            {
                copy.Tools[id] = policy;
            }

            result.Consumers[consumer] = copy;
        }

        return result;
    }

    public void Save(AgentToolSettings value) => settings.SetSection(Section, value);
}
