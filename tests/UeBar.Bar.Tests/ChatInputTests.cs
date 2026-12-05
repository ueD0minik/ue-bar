// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Bar.Tests;

/// <summary>P3-3: pasted paragraphs in fields with one line, and the place of the chat window.</summary>
public sealed class ChatInputTests
{
    [Theory]
    [InlineData("Erster Absatz.\r\n\r\nZweiter Absatz.\r\nDritter.", "Erster Absatz. Zweiter Absatz. Dritter.")]
    [InlineData("  a  \n\n\n  b\r", "a b")]
    [InlineData("eine Zeile", "eine Zeile")]
    [InlineData("\r\n", "")]
    public void Lines_become_one_line_instead_of_being_cut(string pasted, string expected)
    {
        Assert.Equal(expected, TextInputRules.ToSingleLine(pasted));
    }

    [Fact]
    public void Line_breaks_are_found()
    {
        Assert.True(TextInputRules.HasLineBreak("a\nb"));
        Assert.True(TextInputRules.HasLineBreak("a\rb"));
        Assert.False(TextInputRules.HasLineBreak("a b"));
        Assert.False(TextInputRules.HasLineBreak(null));
        Assert.Equal(8, TextInputRules.ChatInputMaxLines);
    }

    private static readonly DipRect Laptop = new(0, 0, 1536, 816);
    private static readonly DipRect Monitor = new(1536, -200, 2560, 1400);

    [Fact]
    public void The_chat_window_comes_back_where_it_was()
    {
        var saved = ChatPlacement.Save(new DipRect(1800.04, 100, 700, 650));
        Assert.Equal(new DipRect(1800, 100, 700, 650), ChatPlacement.Restore(saved, [Laptop, Monitor]));
    }

    [Fact]
    public void Nothing_saved_or_a_monitor_gone_opens_it_near_the_mouse()
    {
        Assert.Null(ChatPlacement.Restore(null, [Laptop]));
        Assert.Null(ChatPlacement.Restore(new ChatWindowSettings { Left = 10 }, [Laptop]));
        var onMonitor = ChatPlacement.Save(new DipRect(2500, 300, 600, 500));
        Assert.Null(ChatPlacement.Restore(onMonitor, [Laptop])); // the monitor is not there (school, train)
        Assert.Null(ChatPlacement.Restore(new ChatWindowSettings { Left = double.NaN, Top = 0, Width = 600, Height = 500 }, [Laptop]));
    }

    [Fact]
    public void A_window_that_is_too_big_or_partly_off_screen_is_made_to_fit()
    {
        var huge = ChatPlacement.Restore(new ChatWindowSettings { Left = 1300, Top = 10, Width = 3000, Height = 2000 }, [Laptop])!.Value;
        Assert.Equal((1536d, 816d), (huge.Width, huge.Height));
        Assert.True(huge.X <= Laptop.Right - 120);

        var tiny = ChatPlacement.Restore(new ChatWindowSettings { Left = 100, Top = 100, Width = 50, Height = 50 }, [Laptop])!.Value;
        Assert.Equal((ChatPlacement.MinWidth, ChatPlacement.MinHeight), (tiny.Width, tiny.Height));

        // The top edge above the screen: it could not be dragged any more – not restored.
        Assert.Null(ChatPlacement.Restore(new ChatWindowSettings { Left = 100, Top = -300, Width = 600, Height = 500 }, [Laptop]));
    }
}
