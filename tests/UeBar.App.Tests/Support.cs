// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Windows;
using System.Windows.Threading;
using UeBar.App.ContentActions;
using UeBar.Bar;

namespace UeBar.App.Tests;

/// <summary>Runs code on an STA thread with the app's resources loaded (one Application per test process).</summary>
internal static class Wpf
{
    private static readonly Lock Gate = new();
    private static Thread? _thread;
    private static Dispatcher? _dispatcher;
    private static Application? _app;

    public static T Run<T>(Func<T> work)
    {
        lock (Gate)
        {
            if (_dispatcher is null)
            {
                using var ready = new ManualResetEventSlim();
                _thread = new Thread(() =>
                {
                    // A plain Application with the app's resources – the real App would start everything in OnStartup.
                    // Like the app (BarSettings.SoftwareRendering, default on): software rendering for every window.
                    System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                    var app = new Application();
                    foreach (var dictionary in new[] { "Themes/BarTheme.xaml", "Bar/Views/ElementViews.xaml" })
                    {
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/ueBar;component/{dictionary}") });
                    }

                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown; // closing a test window must not end the app
                    _app = app;
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                })
                { IsBackground = true, Name = "WPF test" };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                ready.Wait();
            }
        }

        Exception? error = null;
        T result = default!;
        _dispatcher!.Invoke(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    throw new InvalidOperationException($"No Application (created {_app is not null}, dispatcher shut down {_dispatcher!.HasShutdownStarted})");
                }

                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        return result;
    }
}

/// <summary>
/// The only way tests touch the real clipboard (P3-1-Fix 1, a repository test makes sure): every text is marked so that
/// neither the Windows history nor clipboard tools take it, and the user's content goes back afterwards – also marked.
/// </summary>
internal static class TestClipboard
{
    public static object? Save() => new SelectionAction.WindowsSelectionIo().Snapshot();

    public static void SetPrivate(string text)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        Mark(data);
        Clipboard.SetDataObject(data, copy: true);
    }

    /// <summary>P3-3: a picture on the clipboard (like a screenshot), marked the same way.</summary>
    public static void SetPrivateImage(System.Windows.Media.Imaging.BitmapSource image)
    {
        var data = new DataObject();
        data.SetImage(image);
        Mark(data);
        Clipboard.SetDataObject(data, copy: true);
    }

    /// <summary>Puts the saved content back, marked as well (it was in the history already).</summary>
    public static void Restore(object? saved)
    {
        var data = saved as DataObject ?? new DataObject();
        Mark(data);
        Clipboard.SetDataObject(data, copy: true);
    }

    public static string Text() => Clipboard.GetText();

    /// <summary>The value of "CanIncludeInClipboardHistory" (-1 = not there).</summary>
    public static int HistoryMark() => Clipboard.GetData(ClipboardPrivacy.HistoryFormat) is MemoryStream stream ? BitConverter.ToInt32(stream.ToArray()) : -1;

    private static void Mark(DataObject data)
    {
        data.SetData(ClipboardPrivacy.HistoryFormat, new MemoryStream(BitConverter.GetBytes(0)), autoConvert: false);
        data.SetData(ClipboardPrivacy.ExcludeFormat, new MemoryStream(BitConverter.GetBytes(0)), autoConvert: false);
    }
}
