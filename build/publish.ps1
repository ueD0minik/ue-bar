# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Dominik Poschinger
# ue Bar – delivery (M7, SPEC 3; plugins: P2-1). Builds into app/dist/:
#   ueBar-Setup-<version>.exe           installer (Inno Setup, German/English), framework-dependent, downloads the .NET 10 Desktop Runtime if needed
#   ueBar-<version>-portable.exe        one file, self-contained, without trimming (WPF does not handle it reliably)
#   UeBar.Sdk.<api version>.nupkg       the SDK plugins are built against
#   ueBar-plugin-hello-<version>.zip    sample plugin (samples/HelloPlugin), to try "Add plugin …"
#   ueBar-plugin-dummy-<version>.zip    test module for developers (not part of the installer)
#   SHA256SUMS                          SHA-256 of all of the above (format of sha256sum; check with Get-FileHash)
#   RELEASE-NOTES.md                    one line for the release description: where the SDK package of this version is
# The SDK package is only there when its version is new (P3-3, build/check-sdk-release.ps1).
# Plugin ZIPs hold one folder named after the plugin ID (P3-2): unzipped into plugins\ they give plugins\<id>\, and the
# portable exe also takes the ZIP as it is from plugins\ next to it.
# The bundled plugins (Home Assistant) go to plugins\<id>\ next to the app; the portable exe carries
# them inside and unpacks them on the first start.
# The version is in one place: app/Directory.Build.props (<Version>).
# Call (from any folder):  powershell -ExecutionPolicy Bypass -File app/build/publish.ps1 [-SkipTests]
param([switch]$SkipTests)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$app = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $app "dist"
$stage = Join-Path $dist "stage"
$project = Join-Path $app "src/UeBar.App/UeBar.App.csproj"

# Version from Directory.Build.props
[xml]$props = Get-Content (Join-Path $app "Directory.Build.props") -Raw
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw "No <Version> in Directory.Build.props" }
Write-Host "ue Bar $version" -ForegroundColor Cyan

# Look for Inno Setup – if it is missing: say exactly what to do and stop.
$iscc = @(
    (Get-Command iscc.exe -ErrorAction SilentlyContinue).Source,
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) {
    Write-Host ""
    Write-Host "Inno Setup 6 is missing. Please install it and run the script again:" -ForegroundColor Yellow
    Write-Host "    winget install --id JRSoftware.InnoSetup -e"
    exit 1
}

if (-not $SkipTests) {
    Write-Host "Tests …" -ForegroundColor Cyan
    # On GitHub exactly the tests of the Build workflow, through the same script and filters (test.ps1 -Ci); locally
    # everything, including the tests that need a real desktop with a GPU (LocalDesktop).
    $tests = Join-Path $PSScriptRoot "test.ps1"
    if ($env:GITHUB_ACTIONS -eq "true") {
        powershell -NoProfile -ExecutionPolicy Bypass -File $tests -Ci -Trx results
        if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
        powershell -NoProfile -ExecutionPolicy Bypass -File $tests -Ci -Desktop -NoBuild -Trx desktop
        if ($LASTEXITCODE -ne 0) { throw "Desktop tests failed" }
    } else {
        powershell -NoProfile -ExecutionPolicy Bypass -File $tests -Full -Release
        if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
    }
}

if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $dist, $stage | Out-Null

# 1) Framework-dependent for the installer (ReadyToRun: faster cold start)
Write-Host "Publishing (installer variant) …" -ForegroundColor Cyan
$installDir = Join-Path $stage "app"
dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o $installDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (installer) failed" }
Get-ChildItem $installDir -Recurse -Include *.pdb, UeBar.Sdk.xml | Remove-Item
$pluginsDir = Join-Path $installDir "plugins"
if (-not (Test-Path (Join-Path $pluginsDir "bundled.sha256"))) { throw "Bundled plugins are missing in $pluginsDir" }

# The bundled plugins exactly as published (precompiled, with the checksum list) – for the portable exe.
$pluginsZip = Join-Path $stage "bundled-plugins.zip"
Compress-Archive -Path (Join-Path $pluginsDir "*") -DestinationPath $pluginsZip -Force

# 2) Portable: one file, self-contained, without trimming. Native WPF parts are extracted on the first start.
Write-Host "Publishing (portable single exe) …" -ForegroundColor Cyan
$portableDir = Join-Path $stage "portable"
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:PublishReadyToRun=true -p:PublishTrimmed=false -p:DebugType=none -p:StageBundledPlugins=false "-p:BundledPluginsZip=$pluginsZip" `
    -o $portableDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (portable) failed" }
$portable = Join-Path $dist "ueBar-$version-portable.exe"
Copy-Item (Join-Path $portableDir "ueBar.exe") $portable -Force

# 3) Installer
Write-Host "Building installer …" -ForegroundColor Cyan
& $iscc /Q "/DAppVersion=$version" "/DSourceDir=$installDir" "/DOutputDir=$dist" (Join-Path $app "installer/ueBar.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
$setup = Join-Path $dist "ueBar-Setup-$version.exe"

# 4) For plugin developers: SDK package, sample plugin, test module
Write-Host "Packing SDK and plugins …" -ForegroundColor Cyan
Get-ChildItem $dist -Filter "UeBar.Sdk.*.nupkg" | Remove-Item
dotnet pack (Join-Path $app "src/UeBar.Sdk/UeBar.Sdk.csproj") -c Release -o $dist --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet pack (SDK) failed" }
$sdkPackage = Get-ChildItem $dist -Filter "UeBar.Sdk.*.nupkg" | Select-Object -First 1
# Same version = same file (P3-3): an SDK package whose version is out already is not attached again; the release
# description says where it is. Other content under a released version stops here.
$notes = Join-Path $dist "RELEASE-NOTES.md"
$tag = if ($env:GITHUB_REF_NAME) { $env:GITHUB_REF_NAME } else { "v$version" }
& (Join-Path $PSScriptRoot "check-sdk-release.ps1") -Package $sdkPackage.FullName -Tag $tag -NotesFile $notes
$sdkPackage = Get-ChildItem $dist -Filter "UeBar.Sdk.*.nupkg" | Select-Object -First 1

$pluginZips = @()
foreach ($plugin in @("samples/HelloPlugin/HelloPlugin.csproj", "plugins/Dummy/src/UeBar.Modules.Dummy.csproj")) {
    $packDir = Join-Path $stage ("pack-" + [IO.Path]::GetFileNameWithoutExtension($plugin))
    # Trailing slash: a property given on the command line cannot be completed by the targets (it stays as given).
    dotnet build (Join-Path $app $plugin) -c Release -t:PackPlugin "-p:PluginStageDir=$packDir/" --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "PackPlugin failed for $plugin" }
    foreach ($zip in Get-ChildItem $packDir -Filter *.zip) {
        # Since SDK 1.9 PackPlugin puts the plugin folder itself into the ZIP (<id>/plugin.json …) – checked, then taken as it is.
        $archive = [IO.Compression.ZipFile]::OpenRead($zip.FullName)
        try { $manifests = @($archive.Entries | Where-Object { $_.FullName -match '^[^/]+/plugin[.]json$' -and $_.FullName -notmatch '[\x5C]' }) } finally { $archive.Dispose() }
        if ($manifests.Count -ne 1) { throw "$($zip.Name): expected exactly one folder with plugin.json in the ZIP" }
        $target = Join-Path $dist ("ueBar-plugin-" + $zip.Name)
        Copy-Item $zip.FullName $target -Force
        $pluginZips += Get-Item $target
    }
}

# 5) SHA256SUMS of everything this build publishes ("<sha256>  <file>", lower case, LF, no BOM) – P3-2
$published = @((Get-Item $setup), (Get-Item $portable)) + @($sdkPackage | Where-Object { $_ }) + $pluginZips
$sums = ($published | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }) -join "`n"
$sumsFile = Join-Path $dist "SHA256SUMS"
[IO.File]::WriteAllText($sumsFile, $sums + "`n", (New-Object Text.UTF8Encoding($false)))

function Size($bytes) { "{0:N1} MB" -f ($bytes / 1MB) }
$installedBytes = (Get-ChildItem $installDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ""
Write-Host "Done:" -ForegroundColor Green
Write-Host ("  Installer        {0,-38} {1}" -f (Split-Path -Leaf $setup), (Size (Get-Item $setup).Length))
Write-Host ("  Portable         {0,-38} {1}" -f (Split-Path -Leaf $portable), (Size (Get-Item $portable).Length))
Write-Host ("  Installed        {0,-38} {1}" -f "%LOCALAPPDATA%\Programs\ueBar", (Size $installedBytes))
if ($sdkPackage) { Write-Host ("  SDK package      {0,-38} {1:N0} KB" -f $sdkPackage.Name, ($sdkPackage.Length / 1KB)) }
else { Write-Host "  SDK package      unchanged – not attached again (see RELEASE-NOTES.md)" }
foreach ($zip in $pluginZips) { Write-Host ("  Plugin           {0,-38} {1:N0} KB" -f $zip.Name, ($zip.Length / 1KB)) }
Write-Host ("  Checksums        {0,-38} {1} files" -f "SHA256SUMS", $published.Count)
