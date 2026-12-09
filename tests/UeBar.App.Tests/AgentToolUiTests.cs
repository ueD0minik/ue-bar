// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UeBar.App.ContentActions;
using UeBar.App.Localization;
using UeBar.Core.Agent;
using UeBar.Core.Modules;
using UeBar.Sdk;

namespace UeBar.App.Tests;

/// <summary>P3-4 with a real window: the question of a tool step in the chat – "Run", "Always allow", "Undo".</summary>
[Trait("Category", "Desktop")]
public sealed class AgentToolStepTests
{
    [Fact]
    public async Task Run_with_always_allow_answers_the_waiting_tool_and_a_done_step_offers_undo()
    {
        await using var env = await ChatEnv.StartAsync();
        var (window, view, chat) = Wpf.Run(() =>
        {
            var (w, v) = env.ShowChat();
            return (w, v, env.Ui.Shown.Count > 0 ? env.Ui.Shown[^1] : null);
        });
        var session = Wpf.Run(() => SessionOf(view));
        IAgentToolChat steps = session;
        var id = steps.AddStep("WLAN ausschalten", AgentToolKind.Control, ask: true, allowAlways: true);
        var decision = steps.WaitForDecisionAsync(id, default);

        Wpf.Run(() =>
        {
            Render(view);
            var always = Descendants(view).OfType<CheckBox>().Single(c => c.Content is TextBlock t && t.Text == Loc.Get("Chat_StepAlways"));
            ((IToggleProvider)new CheckBoxAutomationPeer(always).GetPattern(PatternInterface.Toggle)!).Toggle();
            Press(view, Loc.Get("Chat_StepRun"));
            return 0;
        });

        var answer = await decision.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new AgentToolDecision(true, true), answer);

        var undone = false;
        steps.FinishStep(id, AgentStepOutcome.Done, undo: _ =>
        {
            undone = true;
            return Task.FromResult(true);
        });
        Wpf.Run(() =>
        {
            Render(view);
            Press(view, Loc.Get("Chat_StepUndo"));
            return 0;
        });
        Assert.True(await Wait.UntilAsync(() => undone));
        Assert.True(await Wait.UntilAsync(() => session.ToolSteps.Single().State == ToolStepState.Undone));
        Wpf.Run(() =>
        {
            window.Close();
            return chat;
        });
    }

    private static ContentActionSession SessionOf(ChatView view) =>
        (ContentActionSession)typeof(ChatView).GetField("_session", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;

    internal static void Render(ChatView view)
    {
        view.Update();
        view.UpdateLayout();
        view.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, () => { });
    }

    private static void Press(DependencyObject root, string name)
    {
        var button = Descendants(root).OfType<Button>().First(b => b.Content is StackPanel p && Descendants(p).OfType<TextBlock>().Any(t => t.Text == name)
            || b.Content is string s && s == name
            || System.Windows.Automation.AutomationProperties.GetName(b) == name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
        button.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, () => { });
    }

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var inner in Descendants(child))
            {
                yield return inner;
            }
        }
    }
}

/// <summary>
/// P3-4 point 0a: native memory under load – a chat with many large pictures and Markdown answers, opened and closed
/// again and again. Runs only with <c>UEBAR_MEASURE=1</c> (writes the numbers to <c>UEBAR_MEASURE_OUT</c>).
/// </summary>
[Trait("Category", "Manual")]
public sealed class ChatMemoryMeasurement
{
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    [Fact]
    public async Task Chat_with_pictures_opened_and_closed_does_not_keep_native_memory()
    {
        if (Environment.GetEnvironmentVariable("UEBAR_MEASURE") != "1")
        {
            return;
        }

        var report = new StringBuilder();
        void Measure(string label)
        {
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Wpf.Run(() =>
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
                return 0;
            });
            using var me = Process.GetCurrentProcess();
            me.Refresh();
            var gc = GC.GetGCMemoryInfo().TotalCommittedBytes;
            var line = $"{label,-34} private {me.PrivateMemorySize64 / 1048576.0,7:0.0} MB  gc {gc / 1048576.0,6:0.0} MB  native {(me.PrivateMemorySize64 - gc) / 1048576.0,7:0.0} MB  gdi {GetGuiResources(me.Handle, 0),5}  user {GetGuiResources(me.Handle, 1),5}  handles {me.HandleCount,5}";
            report.AppendLine(line);
        }

        await using var env = await ChatEnv.StartAsync();
        Measure("start");
        var pictures = Enumerable.Range(0, 4).Select(Picture).ToList();
        Measure("4 pictures 1920x1080 made");

        for (var round = 1; round <= 12; round++)
        {
            var (window, view) = Wpf.Run(() => env.ShowChat());
            var session = Wpf.Run(() => (ContentActionSession)typeof(ChatView).GetField("_session", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!);
            for (var turn = 0; turn < 5; turn++)
            {
                session.Attach(ChatAttachment.FromImage(pictures[turn % 4]));
                session.Attach(ChatAttachment.FromImage(pictures[(turn + 1) % 4]));
                await session.SendAsync($"Bild {turn}: was steht da?");
                Wpf.Run(() =>
                {
                    AgentToolStepTests.Render(view);
                    return 0;
                });
            }

            Wpf.Run(() =>
            {
                window.Close();
                return 0;
            });
            session.Clear();
            if (round is 1 or 3 or 6 or 9 or 12)
            {
                Measure($"after round {round} (10 pictures each)");
            }
        }

        var text = report.ToString();
        if (Environment.GetEnvironmentVariable("UEBAR_MEASURE_OUT") is { Length: > 0 } file)
        {
            await File.WriteAllTextAsync(file, text);
        }

        Console.WriteLine(text);
    }

    private static byte[] Picture(int seed) => Wpf.Run(() =>
    {
        const int width = 1920, height = 1080;
        var random = new Random(seed);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var noise = (byte)random.Next(40);
            pixels[i] = (byte)(i / 4 % width * 255 / width ^ noise);
            pixels[i + 1] = (byte)(i / 4 / width * 255 / height);
            pixels[i + 2] = (byte)(seed * 60 + noise);
            pixels[i + 3] = 255;
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    });
}
