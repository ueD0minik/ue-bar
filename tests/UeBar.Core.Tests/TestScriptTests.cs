// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Diagnostics;

namespace UeBar.Core.Tests;

/// <summary>
/// P3-5: <c>build/test.ps1</c> under Windows PowerShell 5 – it stopped at the first line dotnet wrote to stderr, so the
/// details of a failed test were missing. A small test project in the temp folder with one passing and one failing test
/// (message over several lines) runs through the script; the failure must come out in full.
/// </summary>
[Trait("Category", "Slow")]
public sealed class TestScriptTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "uebar-ps5-probe-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Test_script_under_powershell_5_shows_failed_tests_in_full()
    {
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell))
        {
            return; // no Windows PowerShell 5 on this machine
        }

        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "Probe.Tests.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <IsPackable>false</IsPackable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_folder, "ProbeTests.cs"), """
            namespace Probe;
            public class ProbeTests
            {
                [Xunit.Fact]
                public void Passes() { }

                [Xunit.Fact]
                public void Fails_with_details()
                {
                    System.Console.Error.WriteLine("some stderr output of the test");
                    Xunit.Assert.Fail("first line of the reason" + System.Environment.NewLine + "SECOND-LINE-OF-THE-REASON");
                }
            }
            """);
        var script = Path.Combine(SourceTree.AppRoot, "build", "test.ps1");
        var start = new ProcessStartInfo(powershell)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Project", _folder })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        var output = await process.StandardOutput.ReadToEndAsync(limit.Token);
        await process.WaitForExitAsync(limit.Token);
        var all = output + await error;

        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("Fails_with_details", all, StringComparison.Ordinal);
        Assert.Contains("first line of the reason", all, StringComparison.Ordinal);
        Assert.Contains("SECOND-LINE-OF-THE-REASON", all, StringComparison.Ordinal);
        Assert.Contains("ProbeTests.cs", all, StringComparison.Ordinal); // the stack
        Assert.Matches("(Fehler beim Testlauf|Test Run Failed|Fehler!|Failed!)", all);
        Assert.Contains("Duration:", all, StringComparison.Ordinal); // the script ran to its end
    }
}
