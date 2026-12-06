// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using UeBar.Sdk;

namespace UeBar.Bar.Tests;

/// <summary>P3-3-Fix 1: the four rules of Ctrl+V in the chat, and lists in plugin settings (order, standard entries).</summary>
public sealed class ChatPasteAndListTests
{
    [Theory]
    [InlineData(false, true, 0, 0, ChatPasteKind.Images, 0)]             // 1. only a picture
    [InlineData(false, false, 2, 1, ChatPasteKind.Images, 1)]            // 2. image files (one other file left out)
    [InlineData(true, false, 1, 0, ChatPasteKind.Images, 0)]             // 2. image files win over a file name as text
    [InlineData(true, true, 0, 0, ChatPasteKind.TextWithImageHint, 0)]   // 3. text and picture (Office, browser)
    [InlineData(true, false, 0, 0, ChatPasteKind.Text, 0)]               // 4. only text
    [InlineData(false, false, 0, 2, ChatPasteKind.Nothing, 2)]           // only other files: nothing, said so
    [InlineData(false, false, 0, 0, ChatPasteKind.Nothing, 0)]
    public void Ctrl_v_follows_the_four_rules(bool text, bool picture, int imageFiles, int otherFiles, ChatPasteKind kind, int ignored)
    {
        Assert.Equal(new ChatPaste(kind, ignored), ChatPasteRules.Decide(text, picture, imageFiles, otherFiles));
    }

    [Fact]
    public void Standard_entries_are_found_by_id_and_missing_ones_come_at_the_end()
    {
        var defaults = SettingListRules.Defaults("""[{"id":"a","name":"A"},{"id":"b","name":"B"},{"name":"no id"}]""");
        Assert.Equal(["a", "b"], defaults.Keys);
        Assert.Empty(SettingListRules.Defaults(null));

        List<Dictionary<string, string>> stored = [new() { ["id"] = "b", ["name"] = "Mein B" }, new() { ["id"] = "own", ["name"] = "Eigen" }];
        var shown = SettingListRules.WithMissingDefaults(stored, defaults);
        Assert.Equal(["b", "own", "a"], shown.Select(e => e["id"]));
        Assert.Equal("Mein B", shown[0]["name"]); // what the user set stays
    }

    [Fact]
    public void Entries_move_and_stay_in_range()
    {
        List<string> items = ["a", "b", "c"];
        Assert.True(SettingListRules.Move(items, 2, 0));
        Assert.Equal(["c", "a", "b"], items);
        Assert.True(SettingListRules.Move(items, 0, 9)); // clamped to the end
        Assert.Equal(["a", "b", "c"], items);
        Assert.False(SettingListRules.Move(items, 1, 1));
        Assert.False(SettingListRules.Move(items, 5, 0));
        Assert.False(SettingListRules.Move(items, 0, -3)); // already first
    }

    [Fact]
    public void A_list_of_the_settings_round_trips_through_the_helpers()
    {
        var json = ModuleSettingValues.FormatList([new Dictionary<string, string> { ["id"] = "x", ["name"] = "X" }]);
        Assert.Equal("X", SettingListRules.Defaults(json)["x"]["name"]);
    }
}
