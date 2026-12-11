// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Sdk;

// Contract 1.11 (P3-5): screenshots without picking (for tools of an assistant), image IDs as tool parameters
// (AgentParameterType.Image), tools that ask by default although they only read, and a note per plugin on the settings
// page "Tools".

/// <summary>What <see cref="IScreenCapture"/> takes.</summary>
public enum ScreenCaptureMode
{
    /// <summary>A whole monitor: the one with the mouse, or <see cref="ScreenCaptureRequest.MonitorNumber"/> / <see cref="ScreenCaptureRequest.MonitorName"/>.</summary>
    Monitor,

    /// <summary>The window the user works in (the topmost window that is not one of ue Bar's).</summary>
    ActiveWindow,

    /// <summary>The topmost visible window whose title contains <see cref="ScreenCaptureRequest.WindowTitle"/>.</summary>
    Window,

    /// <summary>A rectangle of the virtual desktop in physical pixels (<see cref="ScreenCaptureRequest.Region"/>).</summary>
    Region,
}

/// <summary>A screenshot without the picking overlay (<see cref="IScreenCapture"/>).</summary>
public sealed record ScreenCaptureRequest(ScreenCaptureMode Mode)
{
    /// <summary>Mode <see cref="ScreenCaptureMode.Monitor"/>: 1 = the first monitor from the left (null = the one with the mouse).</summary>
    public int? MonitorNumber { get; init; }

    /// <summary>Mode <see cref="ScreenCaptureMode.Monitor"/>: part of the monitor's device name (e.g. "DISPLAY2").</summary>
    public string? MonitorName { get; init; }

    /// <summary>Mode <see cref="ScreenCaptureMode.Window"/>: part of the window title (case is ignored).</summary>
    public string? WindowTitle { get; init; }

    /// <summary>Mode <see cref="ScreenCaptureMode.Region"/>: the rectangle in physical pixels of the virtual desktop.</summary>
    public ScreenRect? Region { get; init; }
}

/// <summary>The screenshot (<see cref="IScreenCapture"/>).</summary>
/// <param name="Image">PNG.</param>
/// <param name="Bounds">Where it was on the virtual desktop (physical pixels).</param>
public sealed record ScreenCaptureResult(byte[] Image, ScreenRect Bounds)
{
    /// <summary>Title of the captured window (window modes).</summary>
    public string? WindowTitle { get; init; }

    /// <summary>The monitor with the largest part of the picture.</summary>
    public ScreenMonitor? Monitor { get; init; }

    /// <summary>All monitors at that moment, from left to right.</summary>
    public IReadOnlyList<ScreenMonitor> Monitors { get; init; } = [];
}

/// <summary>
/// Takes a screenshot right away, without the overlay (contract 1.11), offered on the <see cref="IModuleContext"/>
/// (<c>context as IScreenCapture</c>). Windows of ue Bar (bar, chat, pins) are never on the picture. Window modes use the
/// window's own picture where Windows gives one (also if something lies in front of it). Throws
/// <see cref="ArgumentException"/> when the monitor or the window does not exist (the message says which ones there are).
/// </summary>
public interface IScreenCapture
{
    Task<ScreenCaptureResult> CaptureScreenAsync(ScreenCaptureRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// A short note of the plugin on the settings page "Tools" of an assistant (contract 1.11), e.g. "Your token is no
/// administrator – the assistant sees only the devices on your tiles". Read when the page is built; null = no note.
/// In the UI language.
/// </summary>
public interface IAgentToolNote
{
    string? AgentToolNote { get; }
}
