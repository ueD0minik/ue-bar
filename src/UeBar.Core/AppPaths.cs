// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

namespace UeBar.Core;

/// <summary>Storage locations under %APPDATA%\ueBar\ (SPEC 3).</summary>
public sealed class AppPaths
{
    public AppPaths(string rootDirectory)
    {
        Root = rootDirectory;
    }

    /// <summary>Environment variable for a different data folder (tests, portable use).</summary>
    public const string DataDirVariable = "UEBAR_DATA_DIR";

    /// <summary>Set to "1" by every test run (tests/Shared/TestIsolation.cs) – then the real folders are off limits.</summary>
    public const string TestRunVariable = "UEBAR_TEST_RUN";

    private static readonly Lazy<AppPaths> DefaultPaths = new(() => new AppPaths(Checked(
        IsCustom
            ? Path.GetFullPath(Environment.GetEnvironmentVariable(DataDirVariable)!)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ueBar"))));

    /// <summary>
    /// Default: %APPDATA%\ueBar – or the folder from <see cref="DataDirVariable"/>. P3-1-Fix 1: in a test run (see
    /// <see cref="IsTestRun"/>) the real folder throws – a test can never write to the user's data, log or instance lock.
    /// </summary>
    public static AppPaths Default => DefaultPaths.Value;

    /// <summary>Is a data folder other than %APPDATA%\ueBar in use?</summary>
    public static bool IsCustom => Environment.GetEnvironmentVariable(DataDirVariable) is { Length: > 0 };

    /// <summary>Running inside a test host (the variable, or the process is a test host).</summary>
    public static bool IsTestRun =>
        Environment.GetEnvironmentVariable(TestRunVariable) == "1"
        || System.Diagnostics.Process.GetCurrentProcess().ProcessName.StartsWith("testhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder for machine-local data (%LOCALAPPDATA%\ueBar, e.g. unpacked bundled plugins); in its own data folder below it.</summary>
    public static string LocalRoot => Checked(IsCustom
        ? Path.Combine(Default.Root, "local")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ueBar"));

    /// <summary>The real folders of the user, never touched by tests.</summary>
    public static IReadOnlyList<string> RealFolders =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ueBar"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ueBar"),
    ];

    /// <summary>The path, unless a test run would reach the user's real folders.</summary>
    public static string Checked(string path)
    {
        if (IsTestRun)
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            foreach (var real in RealFolders)
            {
                var root = Path.GetFullPath(real).TrimEnd(Path.DirectorySeparatorChar);
                if (full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"A test tried to use the real ue Bar folder {root} – tests run with their own {DataDirVariable}.");
                }
            }
        }

        return path;
    }

    public string Root { get; }
    public string Logs => Path.Combine(Root, "logs");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string LayoutFile => Path.Combine(Root, "layout.json");
    public string DeviceFile => Path.Combine(Root, "device.json");
    public string LayoutSyncFile => Path.Combine(Root, "layout.sync.json");
    public string Backups => Path.Combine(Root, "backups");

    /// <summary>Pins (P2-5): pins.json + images, this device only.</summary>
    public string Pins => Path.Combine(Root, "pins");

    /// <summary>Plugins the user added (one folder per plugin, SPEC 4.4).</summary>
    public string Plugins => Path.Combine(Root, "plugins");

    /// <summary>P3-5: titles and times of an assistant's planned actions – read once at the next start ("expired").</summary>
    public string PlannedActionsFile => Path.Combine(Root, "planned-actions.json");

    /// <summary>Which plugins the user allowed or refused.</summary>
    public string PluginTrustFile => Path.Combine(Root, "plugin-trust.json");
}
