// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Runtime.CompilerServices;

namespace UeBar.Tests.Shared;

/// <summary>
/// P3-1-Fix 1: every test assembly (linked into each test project by Directory.Build.targets) runs with its own data
/// folder and therefore its own single-instance lock – before any test code runs. Together with the check in
/// <c>AppPaths</c> no test can reach the user's %APPDATA%\ueBar or %LOCALAPPDATA%\ueBar, their log or their running ue Bar.
/// </summary>
internal static class TestIsolation
{
    public static string DataDirectory { get; private set; } = "";

#pragma warning disable CA2255 // a module initializer in a test assembly is intended
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Isolate()
    {
        Environment.SetEnvironmentVariable("UEBAR_TEST_RUN", "1");
        DataDirectory = Path.Combine(Path.GetTempPath(), "uebar-tests", $"run-{Environment.ProcessId}");
        Directory.CreateDirectory(DataDirectory);
        Environment.SetEnvironmentVariable("UEBAR_DATA_DIR", DataDirectory);
    }
}
