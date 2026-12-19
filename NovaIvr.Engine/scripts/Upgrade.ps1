<#
.SYNOPSIS
Upgrades the NovaIvr.Engine installation in place.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaIvr.Engine"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$sourceRoot = Split-Path -Parent $PSScriptRoot
$serviceName = "NovaIvrEngine"

# Admin check
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "This script must run as Administrator."
    exit 1
}

$preservedNames = @("appsettings.json", "appsettings.local.json")
$preservedDirs = @("Recordings", "logs", "Audio", "keep")

function Is-Preserved {
    param([string]$Relative)
    $parts = $Relative -split '\\'
    if ($preservedNames -contains $parts[0] -and $parts.Count -eq 1) { return $true }
    if ($preservedDirs -contains $parts[0]) { return $true }
    return $false
}

# Stop service
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne "Stopped") {
    if ($PSCmdlet.ShouldProcess($serviceName, "Stop service")) {
        Stop-Service -Name $serviceName -Force
    }
}

# Enumerate files
$sourceFiles = Get-ChildItem -Path $sourceRoot -Recurse -File | ForEach-Object {
    $_.FullName.Substring($sourceRoot.Length).TrimStart('\')
}
$destFiles = @()
if (Test-Path $InstallPath) {
    $destFiles = Get-ChildItem -Path $InstallPath -Recurse -File | ForEach-Object {
        $_.FullName.Substring($InstallPath.Length).TrimStart('\')
    }
}

# Removed: in dest but not source and not preserved
$removed = @()
foreach ($f in $destFiles) {
    if (Is-Preserved $f) { continue }
    if ($sourceFiles -contains $f) { continue }
    $removed += $f
}

# Added: in source but not dest (excluding preserved files that exist)
$added = @()
foreach ($f in $sourceFiles) {
    if (Is-Preserved $f) { continue }
    if ($destFiles -contains $f) { continue }
    $added += $f
}

if ($PSCmdlet.ShouldProcess($InstallPath, "Upgrade")) {
    Write-Host "Files to remove:"
    foreach ($f in $removed) { Write-Host "  - $f" }
    Write-Host "Files to add:"
    foreach ($f in $added) { Write-Host "  + $f" }
}

if ($WhatIfPreference) {
    exit 0
}

# Remove files
foreach ($f in $removed) {
    $target = Join-Path $InstallPath $f
    if (Test-Path $target) { Remove-Item -Path $target -Force }
}

# Copy source files (skip preserved)
foreach ($f in $sourceFiles) {
    if (Is-Preserved $f) { continue }
    $src = Join-Path $sourceRoot $f
    $dst = Join-Path $InstallPath $f
    $parent = Split-Path -Parent $dst
    if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    Copy-Item -Path $src -Destination $dst -Force
}

# If preserved files missing in dest, copy from source (never overwrite existing)
foreach ($name in $preservedNames) {
    $src = Join-Path $sourceRoot $name
    $dst = Join-Path $InstallPath $name
    if ((Test-Path $src) -and -not (Test-Path $dst)) {
        Copy-Item -Path $src -Destination $dst -Force
    }
}

# Start service
if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    if ($PSCmdlet.ShouldProcess($serviceName, "Start service")) {
        Start-Service -Name $serviceName
    }
}

Write-Host "Upgrade complete."
exit 0