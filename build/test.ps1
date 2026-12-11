# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Dominik Poschinger
# Tests with short output (P3-1): a summary per test project and only the failed tests with their messages.
#   powershell -File app/build/test.ps1                  fast: without the categories Slow and Desktop
#   powershell -File app/build/test.ps1 -Full            everything (before every commit, tag and push)
#   powershell -File app/build/test.ps1 -Desktop         only the Desktop and LocalDesktop tests (real windows, real clipboard;
#                                                        LocalDesktop = needs a real desktop with a GPU, never in the CI)
#   ... -Project plugins/Clipboard/tests                 only one test project (fast, or with -Full)
#   ... -Filter "FullyQualifiedName~Pin"                 an own filter on top
#   ... -Detailed                                         every test with its result (long)
#   ... -Release                                          Release build (as the CI)
#   ... -NoBuild                                          without building first (right after a build)
#   powershell -File app/build/test.ps1 -Ci              exactly what the CI runs (Release): without Desktop, LocalDesktop, Manual
#   powershell -File app/build/test.ps1 -Ci -Desktop     exactly what the CI runs in its Desktop step (Category=Desktop)
#   ... -Trx <name>                                       also write TestResults/<name>.trx (the workflows upload it)
# The Build workflow and the Release build (publish.ps1 on GitHub) both call -Ci and -Ci -Desktop – one place for the
# filters, so a release never runs other tests than the green build before it (P3-1-Fix 2).
param([switch]$Full, [switch]$Desktop, [switch]$Detailed, [switch]$Release, [switch]$NoBuild, [switch]$Ci, [string]$Project, [string]$Filter, [string]$Trx)
$ErrorActionPreference = "Stop"
$app = Split-Path -Parent $PSScriptRoot
# The CI Desktop step: only the WPF app has Desktop tests.
if ($Ci -and $Desktop -and -not $Project) { $Project = "tests/UeBar.App.Tests" }
$target = if ($Project -and [IO.Path]::IsPathRooted($Project)) { $Project } elseif ($Project) { Join-Path $app $Project } else { Join-Path $app "UeBar.sln" }
$config = if ($Release -or $Ci) { "Release" } else { "Debug" }

$filters = @()
if ($Ci -and $Desktop) { $filters += "Category=Desktop" }
elseif ($Ci) { $filters += "Category!=Desktop&Category!=LocalDesktop&Category!=Manual" }
elseif ($Desktop) { $filters += "Category=Desktop|Category=LocalDesktop" }
elseif (-not $Full) { $filters += "Category!=Slow&Category!=Desktop&Category!=LocalDesktop" }
if ($Filter) { $filters += $Filter }
$arguments = @("test", $target, "-c", $config, "--nologo", "-v", "q")
# P3-5: every part in brackets – "&" binds stronger than "|", so "-Desktop -Filter x" ran every Desktop test before.
if ($filters.Count -gt 0) { $arguments += @("--filter", (($filters | ForEach-Object { "($_)" }) -join "&")) }
# P3-5: always the normal console logger – with "-v q" alone dotnet test prints no reason of a failed test; the loop
# below keeps only summaries and failed tests (unless -Detailed).
$arguments += @("--logger", "console;verbosity=normal")
if ($NoBuild) { $arguments += "--no-build" }
if ($Trx) { $arguments += @("--logger", "trx;LogFileName=$Trx.trx") }

# P3-4: a run over every project runs them side by side – time limits of single runs (OCR < 1 s) get more room there.
if (-not $Project) { $env:UEBAR_TEST_UNDER_LOAD = "1" } else { Remove-Item Env:UEBAR_TEST_UNDER_LOAD -ErrorAction SilentlyContinue }

$kind = if ($Ci -and $Desktop) { "CI Desktop" } elseif ($Ci) { "CI" } elseif ($Desktop) { "Desktop" } elseif ($Full) { "full" } else { "fast" }
Write-Host "Tests ($kind, $config): $(if ($Project) { $Project } else { 'all projects' })" -ForegroundColor Cyan
$clock = [Diagnostics.Stopwatch]::StartNew()
# P3-5: Windows PowerShell 5 turns every stderr line of a program into an error record when it is redirected – with
# "Stop" the first one ended the script and the details of failed tests were lost. Here only for the dotnet run.
$ErrorActionPreference = "Continue"
$output = & dotnet @arguments 2>&1 | ForEach-Object { if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.Exception.Message } else { "$_" } }
$code = $LASTEXITCODE
$ErrorActionPreference = "Stop"
$inFailure = $false
foreach ($line in $output) {
    $text = "$line"
    if ($Detailed) { Write-Host $text; continue }
    # Summaries, build errors and failed tests in full (name, message, stack) – nothing about passed tests.
    if ($text -match '^(Testlauf f\S+r|Test run for) "([^"]+)"') { $inFailure = $false; Write-Host ([IO.Path]::GetFileName($Matches[2])) -ForegroundColor Cyan }
    elseif ($text -match "(Bestanden!|Passed!|Der Testlauf war erfolgreich|Test Run Successful)") { $inFailure = $false; Write-Host $text.Trim() -ForegroundColor Green }
    elseif ($text -match "(Fehler!|Failed!|Fehler beim Testlauf|Test Run Failed)") { $inFailure = $false; Write-Host $text.Trim() -ForegroundColor Red }
    elseif ($text -match "^\s*(Gesamtzahl Tests|Total tests|Bestanden:|Passed:|Nicht bestanden:|Failed:|\S+bersprungen:|Skipped:|Gesamtzeit|Total time)") { $inFailure = $false; Write-Host "  $($text.Trim())" }
    elseif ($text -match "^\s*(Failed|Fehler|\[xUnit\.net [^\]]*\]\s+.*\[FAIL\])\s") { $inFailure = $true; Write-Host $text -ForegroundColor Red }
    elseif ($text -match "(Kein Test entspricht|No test matches)") { $inFailure = $false; Write-Host "  No test matches the filter" -ForegroundColor Yellow }
    elseif ($text -match "^\s*(Passed|Bestanden|Skipped|Übersprungen)\s") { $inFailure = $false }
    elseif ($inFailure -or $text -match "error [A-Z]+\d+|\[FAIL\]|abgebrochen|aborted|crashed|abgestürzt") { Write-Host $text }
}
Write-Host ("Duration: {0:N1} s" -f $clock.Elapsed.TotalSeconds)
exit $code
