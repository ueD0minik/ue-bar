// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Bar;

/// <summary>What Ctrl+V in the chat field does (P3-3-Fix 1).</summary>
public enum ChatPasteKind
{
    /// <summary>Nothing usable on the clipboard.</summary>
    Nothing,

    /// <summary>Text into the field.</summary>
    Text,

    /// <summary>The picture or the image files as attachments.</summary>
    Images,

    /// <summary>Text into the field, and a short hint "also a picture – attach it as an image".</summary>
    TextWithImageHint,
}

/// <summary>The decision and how many files of a file list were left out (not images).</summary>
public sealed record ChatPaste(ChatPasteKind Kind, int IgnoredFiles = 0);

/// <summary>
/// Ctrl+V in the chat (P3-3-Fix 1, replaces "an image only without text" of 1.10.0):
/// <list type="number">
/// <item>only a picture, no text → the picture is attached,</item>
/// <item>a file list with image files → these images are attached, other files are left out (and said so),</item>
/// <item>text and a picture (Office, a browser) → the text, plus a hint that attaches the picture on a click,</item>
/// <item>only text → the text.</item>
/// </list>
/// </summary>
public static class ChatPasteRules
{
    /// <summary>How long the hint "also a picture" stays.</summary>
    public static readonly TimeSpan HintTime = TimeSpan.FromSeconds(8);

    public static ChatPaste Decide(bool hasText, bool hasPicture, int imageFiles, int otherFiles)
    {
        if (imageFiles > 0)
        {
            return new ChatPaste(ChatPasteKind.Images, otherFiles);
        }

        if (hasText)
        {
            return new ChatPaste(hasPicture ? ChatPasteKind.TextWithImageHint : ChatPasteKind.Text);
        }

        if (hasPicture)
        {
            return new ChatPaste(ChatPasteKind.Images, otherFiles);
        }

        return new ChatPaste(ChatPasteKind.Nothing, otherFiles);
    }
}
