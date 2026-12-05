// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Bar;

/// <summary>
/// Pasting text into input fields (P3-3). A field with several lines (the chat) takes the text as it is; a field with
/// one line (quick search, Assist, the edit fields) used to take only the first line of it – now the lines are joined
/// into one instead of cut off.
/// </summary>
public static class TextInputRules
{
    /// <summary>The chat field grows with its text up to this many lines, then it scrolls.</summary>
    public const int ChatInputMaxLines = 8;

    public static bool HasLineBreak(string? text) => text is not null && text.AsSpan().IndexOfAny('\r', '\n') >= 0;

    /// <summary>One line: every line trimmed, empty ones left out, joined with a space ("a\r\n\r\n b" → "a b").</summary>
    public static string ToSingleLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
