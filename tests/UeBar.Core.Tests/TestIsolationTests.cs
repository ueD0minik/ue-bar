// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Text.RegularExpressions;

namespace UeBar.Core.Tests;

/// <summary>
/// P3-1-Fix 1: tests can never reach the user's data (%APPDATA%\ueBar, %LOCALAPPDATA%\ueBar), their log or their running
/// ue Bar, and never write the real clipboard except through the one marked helper.
/// </summary>
public sealed class TestIsolationTests
{
    [Fact]
    public void Every_test_run_has_its_own_data_folder_and_the_real_ones_throw()
    {
        Assert.True(AppPaths.IsTestRun);
        Assert.True(AppPaths.IsCustom);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), AppPaths.Default.Root, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(AppPaths.Default.Root, AppPaths.LocalRoot, StringComparison.OrdinalIgnoreCase);
        foreach (var real in AppPaths.RealFolders)
        {
            Assert.Throws<InvalidOperationException>(() => AppPaths.Checked(real));
            Assert.Throws<InvalidOperationException>(() => AppPaths.Checked(Path.Combine(real, "logs", "uebar.log")));
        }

        Assert.Equal(Path.GetTempPath(), AppPaths.Checked(Path.GetTempPath())); // anything else is fine
    }

    [Fact]
    public void Every_test_project_gets_the_isolation()
    {
        var projects = Directory.EnumerateFiles(SourceTree.AppRoot, "*Tests.csproj", SearchOption.AllDirectories)
            .Where(p => !Regex.IsMatch(p, @"[\/](bin|obj)[\/]"))
            .ToList();
        Assert.True(projects.Count >= 9);
        var targets = File.ReadAllText(Path.Combine(SourceTree.AppRoot, "Directory.Build.targets"));
        Assert.Contains(@"tests\Shared\TestIsolation.cs", targets, StringComparison.Ordinal);
        Assert.Contains("'$(IsTestProject)' == 'true'", targets, StringComparison.Ordinal);
        foreach (var project in projects)
        {
            Assert.Contains("Microsoft.NET.Test.Sdk", File.ReadAllText(project), StringComparison.Ordinal); // makes it a test project
        }
    }

    [Fact]
    public void Tests_touch_the_real_clipboard_only_through_the_marked_helper()
    {
        var allowed = Path.Combine("tests", "UeBar.App.Tests", "Support.cs");
        var direct = new Regex(@"\bClipboard\.(SetText|SetDataObject|SetData|SetImage|SetFileDropList|Clear|GetText|GetData|GetDataObject|ContainsText|ContainsImage)\(|\b(OpenClipboard|SetClipboardData|EmptyClipboard)\b");
        var found = Directory.EnumerateFiles(SourceTree.AppRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(f, @"[\/]tests[\/]") && !Regex.IsMatch(f, @"[\/](bin|obj)[\/]"))
            .Select(f => Path.GetRelativePath(SourceTree.AppRoot, f))
            .Where(f => !f.Equals(allowed, StringComparison.OrdinalIgnoreCase) && !f.EndsWith("TestIsolationTests.cs", StringComparison.Ordinal))
            .Where(f => direct.IsMatch(File.ReadAllText(Path.Combine(SourceTree.AppRoot, f))))
            .ToList();
        Assert.True(found.Count == 0, "Direct clipboard use in tests (use TestClipboard): " + string.Join(", ", found));
        Assert.Contains("ExcludeFormat", File.ReadAllText(Path.Combine(SourceTree.AppRoot, allowed)), StringComparison.Ordinal);
    }
}
