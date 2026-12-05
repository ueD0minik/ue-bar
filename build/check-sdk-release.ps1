# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Dominik Poschinger
# "Same version = same file" for the SDK package (P3-3). Called by publish.ps1 after "dotnet pack":
#   - Is UeBar.Sdk.<version>.nupkg already attached to an earlier release? No → it is new, it stays in dist\.
#   - Yes → its PublicApi.txt must equal the one of the new package (same version, other content stops the release),
#     and the new package is removed from dist\: the release does not attach the same version a second time.
# Writes one line for the release description (where the SDK package of this version is) to -NotesFile.
# Needs the GitHub CLI (gh). On GitHub (GITHUB_ACTIONS) a missing gh or a failed query stops the release; locally
# it only warns and treats the package as new.
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$NotesFile,
    [string]$Repo = "ueD0minik/ue-bar"
)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

function Read-PublicApi([string]$Nupkg) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Nupkg)
    try {
        $entry = $archive.Entries | Where-Object { $_.FullName -eq "PublicApi.txt" } | Select-Object -First 1
        if (-not $entry) { return $null }
        $reader = New-Object IO.StreamReader($entry.Open())
        try { return $reader.ReadToEnd().Replace("`r`n", "`n") } finally { $reader.Dispose() }
    } finally {
        $archive.Dispose()
    }
}

function Write-Notes([string]$Text) {
    [IO.File]::WriteAllText($NotesFile, $Text + "`n", (New-Object Text.UTF8Encoding($false)))
}

$name = Split-Path -Leaf $Package
$version = $name -replace '^UeBar\.Sdk\.(.+)\.nupkg$', '$1'
$onGitHub = $env:GITHUB_ACTIONS -eq "true"
if (-not (Read-PublicApi $Package)) { throw "$name has no PublicApi.txt" }

$releases = $null
if (Get-Command gh -ErrorAction SilentlyContinue) {
    $json = & gh api "repos/$Repo/releases?per_page=100" 2>$null
    if ($LASTEXITCODE -eq 0) { $releases = ($json -join "`n") | ConvertFrom-Json }
}
if ($null -eq $releases) {
    if ($onGitHub) { throw "Could not list the releases of $Repo (gh) – the SDK check needs them" }
    Write-Warning "SDK check: releases of $Repo could not be listed (gh missing or offline) – $name counts as new"
    Write-Notes "**SDK:** ``$name`` (contract $($version -replace '\.\d+$', ''))"
    return
}

# The oldest earlier release that has this package.
$earlier = @($releases | Where-Object { $_.tag_name -ne $Tag -and ($_.assets | Where-Object { $_.name -eq $name }) } |
    Sort-Object { [DateTime]$_.published_at })
if ($earlier.Count -eq 0) {
    Write-Host "SDK check: $name is new" -ForegroundColor Green
    Write-Notes "**SDK:** ``$name`` – new in this release (contract $($version -replace '\.\d+$', ''))."
    return
}

$first = $earlier[0]
$temp = Join-Path ([IO.Path]::GetTempPath()) ("uebar-sdk-check-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $temp | Out-Null
try {
    & gh release download $first.tag_name --repo $Repo --pattern $name --dir $temp
    if ($LASTEXITCODE -ne 0) { throw "Could not download $name from $($first.tag_name)" }
    $old = Read-PublicApi (Join-Path $temp $name)
    $new = Read-PublicApi $Package
    if ($null -eq $old) { throw "$name of $($first.tag_name) has no PublicApi.txt – it cannot be compared. Raise the SDK version." }
    if ($old -ne $new) {
        throw "SDK $version was released in $($first.tag_name) with other content (PublicApi.txt differs). Same version = same file: raise the SDK version (UeBar.Sdk.csproj, CoreApiVersion)."
    }
} finally {
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}

Remove-Item $Package -Force
Write-Host "SDK check: $name is unchanged since $($first.tag_name) – not attached again" -ForegroundColor Green
Write-Notes "**SDK:** unchanged – ``$name`` is in release [$($first.tag_name)]($($first.html_url))."
