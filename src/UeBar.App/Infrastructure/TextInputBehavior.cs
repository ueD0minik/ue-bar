// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Controls;
using UeBar.Bar;

namespace UeBar.App.Infrastructure;

/// <summary>
/// P3-3: pasting text with several lines into a field with one line (<see cref="TextBox.AcceptsReturn"/> off). WPF keeps
/// only the first line then; for every text box of the app the lines are joined into one instead
/// (<see cref="TextInputRules.ToSingleLine"/>). Fields with several lines are not touched.
/// </summary>
internal static class TextInputBehavior
{
    private static int _registered;

    /// <summary>Once per process, before the first window.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 0)
        {
            EventManager.RegisterClassHandler(typeof(TextBox), DataObject.PastingEvent, new DataObjectPastingEventHandler(OnPasting));
        }
    }

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox { AcceptsReturn: false } || !e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
        {
            return;
        }

        if (e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is string text && TextInputRules.HasLineBreak(text))
        {
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, TextInputRules.ToSingleLine(text));
            e.DataObject = data;
        }
    }
}
