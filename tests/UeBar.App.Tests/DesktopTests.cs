// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using UeBar.App.ContentActions;
using UeBar.App.Infrastructure;
using UeBar.App.Settings;
using UeBar.Bar;
using UeBar.Core.Logging;
using UeBar.Core.Settings;

// Real windows and the real clipboard: one test at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace UeBar.App.Tests;

/// <summary>
/// P3-1 with real Windows (category "Desktop"): the app's own dialog with the keyboard, "hide from screen captures"
/// on that dialog, and the clipboard put back after "Send marked text to …". Keys are given to the window directly –
/// no real key presses, the mouse is never moved. The clipboard test keeps its texts out of the Windows history and
/// gives the clipboard its old content back.
/// </summary>
[Trait("Category", "Desktop")]
public sealed class DesktopTests
{
    [Theory]
    [InlineData(Key.Enter, false, true)]   // Enter = the focused button (Yes)
    [InlineData(Key.Escape, false, false)] // Esc = No
    [InlineData(Key.Enter, true, false)]   // a dangerous question starts on No
    [InlineData(Key.Tab, false, false)]    // Tab to "No", then Enter
    public void Own_dialog_answers_the_keyboard(Key key, bool safeDefault, bool expected)
    {
        var answer = Wpf.Run(() =>
        {
            var dialog = new UeDialog("Test?", "ue Bar", DialogKind.Question, DialogButtons.YesNo, safeDefault, null, null);
            dialog.ContentRendered += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (key == Key.Tab)
                {
                    (Keyboard.FocusedElement as UIElement)?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    Press(dialog, Key.Enter);
                }
                else
                {
                    Press(dialog, key);
                }
            });
            dialog.ShowDialog();
            return dialog.Answer;
        });

        Assert.Equal(expected ? DialogAnswer.Confirmed : DialogAnswer.Declined, answer);
    }

    [Fact]
    public void Own_dialog_is_hidden_from_screen_captures()
    {
        var (expected, actual) = Wpf.Run(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "uebar-desktop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var settings = new SettingsService(Path.Combine(folder, "settings.json"), null, NullLogger.Instance);
            settings.Load();
            using var protection = new CaptureProtection(Dispatcher.CurrentDispatcher, new GeneralSettingsStore(settings), NullLogger.Instance);
            protection.Start(); // default since 1.7.0: on
            var dialog = new UeDialog("Info", null, DialogKind.Info, DialogButtons.Ok, false, null, null) { ShowActivated = false, Left = -2000, Top = -2000 };
            uint affinity = 0;
            dialog.ContentRendered += (_, _) =>
            {
                GetWindowDisplayAffinity(new System.Windows.Interop.WindowInteropHelper(dialog).Handle, out affinity);
                dialog.Close();
            };
            dialog.ShowDialog();
            Directory.Delete(folder, recursive: true);
            return (protection.IsAvailable ? protection.ExpectedAffinity : 0u, affinity);
        });

        Assert.Equal(expected, actual);
        Assert.NotEqual(0u, actual);
    }

    [Fact]
    public void Marked_text_copy_puts_the_old_clipboard_back_and_keeps_it_out_of_the_history()
    {
        var (before, after, marked) = Wpf.Run(() =>
        {
            var io = new SelectionAction.WindowsSelectionIo();
            var users = TestClipboard.Save(); // the real content of whoever runs the tests
            try
            {
                TestClipboard.SetPrivate("ue Bar Testtext alt");
                var saved = io.Snapshot();
                TestClipboard.SetPrivate("ue Bar Testtext markiert");
                var copied = io.ReadText();
                Assert.True(io.Restore(saved));
                var back = TestClipboard.Text();
                Assert.Equal(0, TestClipboard.HistoryMark());
                return ("ue Bar Testtext alt", back, copied);
            }
            finally
            {
                TestClipboard.Restore(users);
            }
        });

        Assert.Equal(before, after);
        Assert.Equal("ue Bar Testtext markiert", marked);
    }

    private static void Press(Window window, Key key)
    {
        // P3-1-Fix 1: only once the window is on the screen – without a presentation source WPF throws (inputSource).
        var target = Keyboard.FocusedElement as IInputElement ?? window;
        var source = PresentationSource.FromVisual(window) ?? throw new InvalidOperationException("The dialog is not shown yet");
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
}
