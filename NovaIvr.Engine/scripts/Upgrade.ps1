<#
.SYNOPSIS
Upgrades the NovaIvr.Engine installation in place.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaIvr.Engine",
    [string]$PackageZip,
    [string]$BackupFolder
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot 'NovaIvrCommon.ps1')

function Write-Info { param([string]$Message) Write-Host $Message }
function Write-Fail { param([string]$Message) Write-Error $Message }

$principal = Get-AdminPrincipal
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Fail "This script must run as Administrator."
    exit 1
}

$serviceName = "NovaIvrEngine"

# Resolve source root
$sourceRoot = Split-Path -Parent $PSScriptRoot
$tempExtract = $null
if (-not [string]::IsNullOrWhiteSpace($PackageZip)) {
    $hash = (Get-FileHash -Path $PackageZip -Algorithm SHA256).Hash
    Write-Info "Package SHA-256: $hash"
    $tempExtract = Join-Path $env:TEMP ("novaivr-upgrade-" + [Guid]::NewGuid().ToString('N'))
    Expand-Archive -Path $PackageZip -DestinationPath $tempExtract -Force
    # If the archive has a single top-level folder, use it.
    $children = Get-ChildItem -Path $tempExtract
    if ($children.Count -eq 1 -and $children[0].PSIsContainer) {
        $sourceRoot = $children[0].FullName
    } else {
        $sourceRoot = $tempExtract
    }
}

# Refuse an overlapping package and install folder before the service is stopped or files change.
# With -PackageZip the source is a fresh %TEMP% folder, so the check is not needed for that case.
if ([string]::IsNullOrWhiteSpace($PackageZip)) {
    $folderRelation = Get-FolderRelation -PathA $sourceRoot -PathB $InstallPath
    if ($folderRelation -eq 'Same') {
        Write-Fail "The source folder '$sourceRoot' is the same as the install folder '$InstallPath'. Run Upgrade.ps1 from the package folder, or pass -PackageZip."
        exit 1
    }
    if ($folderRelation -eq 'SourceInsideTarget') {
        Write-Fail "The source folder '$sourceRoot' is inside the install folder '$InstallPath'. Run Upgrade.ps1 from the package folder, not from inside the install folder, or pass -PackageZip."
        exit 1
    }
    if ($folderRelation -eq 'TargetInsideSource') {
        Write-Fail "The install folder '$InstallPath' is inside the source folder '$sourceRoot'. Upgrade would delete the running package folder. Choose an install folder outside the package folder, or pass -PackageZip."
        exit 1
    }
}

# Stop service with bounded wait
$wasRunning = $false
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne 'Stopped') {
        $wasRunning = $true
        if ($PSCmdlet.ShouldProcess($serviceName, "Stop service")) {
            Stop-Service -Name $serviceName -Force
            $stopped = $false
            $deadline = (Get-Date).AddSeconds(60)
            while ((Get-Date) -lt $deadline) {
                $svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
                if ($null -eq $svc -or $svc.Status -eq 'Stopped') { $stopped = $true; break }
                Start-Sleep -Seconds 1
            }
            if (-not $stopped) {
                Write-Fail "Service '$serviceName' did not stop within 60 seconds. No changes made."
                exit 1
            }
        }
    }
}

# Enumerate files
$sourceFiles = @()
if (Test-Path $sourceRoot) {
    $sourceFiles = Get-ChildItem -Path $sourceRoot -Recurse -File | ForEach-Object {
        $_.FullName.Substring($sourceRoot.Length).TrimStart('\')
    }
}

$destFiles = @()
if (Test-Path $InstallPath) {
    $destFiles = Get-ChildItem -Path $InstallPath -Recurse -File | ForEach-Object {
        $_.FullName.Substring($InstallPath.Length).TrimStart('\')
    }
}

# Owner files: *.json in install root not in package (excluding deps/runtimeconfig)
$ownerFiles = @()
foreach ($f in $destFiles) {
    if (Test-IsOwnerFile -RelativePath $f -PackageFiles $sourceFiles) {
        $ownerFiles += $f
    }
}

# Removed: in dest but not source, not preserved, not owner
$removed = @()
foreach ($f in $destFiles) {
    if (Test-IsPreservedItem -RelativePath $f) { continue }
    if ($ownerFiles -contains $f) { continue }
    if ($sourceFiles -contains $f) { continue }
    $removed += $f
}

# Added: in source but not dest, not preserved
$added = @()
foreach ($f in $sourceFiles) {
    if (Test-IsPreservedItem -RelativePath $f) { continue }
    if ($destFiles -contains $f) { continue }
    $added += $f
}

# Kept: preserved + owner + unchanged
$kept = @()
foreach ($f in $destFiles) {
    if (Test-IsPreservedItem -RelativePath $f) { $kept += $f; continue }
    if ($ownerFiles -contains $f) { $kept += $f; continue }
    if ($sourceFiles -contains $f) { $kept += $f }
}

# WhatIf prints lists OUTSIDE ShouldProcess condition
Write-Host "Files to remove:"
foreach ($f in $removed) { Write-Host "  - $f" }
Write-Host "Files to add:"
foreach ($f in $added) { Write-Host "  + $f" }
Write-Host "Files to keep:"
foreach ($f in $kept) { Write-Host "  = $f" }

if ($WhatIfPreference) {
    if ($null -ne $tempExtract) { Remove-Item -Path $tempExtract -Recurse -Force -ErrorAction SilentlyContinue -WhatIf:$false }
    exit 0
}

# Backup
if ([string]::IsNullOrWhiteSpace($BackupFolder)) {
    $BackupFolder = Join-Path (Split-Path -Parent $InstallPath) ("NovaIvr.Engine-backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}

$backupOk = $true
try {
    if (-not (Test-Path $BackupFolder)) {
        New-Item -ItemType Directory -Path $BackupFolder -Force | Out-Null
    }
    foreach ($f in $destFiles) {
        if (Test-IsPreservedItem -RelativePath $f) { continue }
        $src = Join-Path $InstallPath $f
        $dst = Join-Path $BackupFolder $f
        $parent = Split-Path -Parent $dst
        if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        Copy-Item -Path $src -Destination $dst -Force
    }
} catch {
    $backupOk = $false
    Write-Fail "Backup failed: $($_.Exception.Message)"
}

if (-not $backupOk) {
    exit 1
}

# Function to restore from backup on failure
function Restore-FromBackup {
    param([string]$Backup, [string]$Target)
    try {
        if (Test-Path $Backup) {
            Get-ChildItem -Path $Backup -Recurse -File | ForEach-Object {
                $rel = $_.FullName.Substring($Backup.Length).TrimStart('\')
                $dst = Join-Path $Target $rel
                $parent = Split-Path -Parent $dst
                if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
                Copy-Item -Path $_.FullName -Destination $dst -Force
            }
            Write-Host "Restored from backup."
        }
    } catch {
        Write-Fail "Restore from backup failed: $($_.Exception.Message)"
    }
}

# Apply changes with try/catch restore
$applyFailed = $false
try {
    if ($PSCmdlet.ShouldProcess($InstallPath, "Apply upgrade")) {
        # Remove files
        foreach ($f in $removed) {
            $target = Join-Path $InstallPath $f
            if (Test-Path $target) { Remove-Item -Path $target -Force }
        }

        # Remove empty directories left behind (excluding preserved dirs)
        # Copy new files
        foreach ($f in $sourceFiles) {
            if (Test-IsPreservedItem -RelativePath $f) { continue }
            $src = Join-Path $sourceRoot $f
            $dst = Join-Path $InstallPath $f
            $parent = Split-Path -Parent $dst
            if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            Copy-Item -Path $src -Destination $dst -Force
        }

        # Preserved items missing in dest copied from source (never overwrite)
        foreach ($name in @('appsettings.json', 'appsettings.local.json')) {
            $src = Join-Path $sourceRoot $name
            $dst = Join-Path $InstallPath $name
            if ((Test-Path $src) -and -not (Test-Path $dst)) {
                Copy-Item -Path $src -Destination $dst -Force
            }
        }
    }
} catch {
    $applyFailed = $true
    Write-Fail "Upgrade failed: $($_.Exception.Message)"
    Restore-FromBackup -Backup $BackupFolder -Target $InstallPath
}

if ($applyFailed) {
    if ($null -ne $tempExtract) { Remove-Item -Path $tempExtract -Recurse -Force -ErrorAction SilentlyContinue -WhatIf:$false }
    exit 1
}

# Key comparison for appsettings.json
$packageSettingsPath = Join-Path $sourceRoot "appsettings.json"
$ownerSettingsPath = Join-Path $InstallPath "appsettings.json"
if ((Test-Path $packageSettingsPath) -and (Test-Path $ownerSettingsPath)) {
    try {
        $result = Compare-AppSettingsKeys -PackageFile $packageSettingsPath -OwnerFile $ownerSettingsPath
        Write-AppSettingsKeyComparison -Comparison $result
    } catch {
        Write-Host "WARNING: Could not compare appsettings keys: $($_.Exception.Message)"
    }
}

# Start service only if running before
if ($wasRunning) {
    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
        if ($PSCmdlet.ShouldProcess($serviceName, "Start service")) {
            Start-Service -Name $serviceName
            Write-Info "Service '$serviceName' started."
        }
    }
}

if ($null -ne $tempExtract) {
    Remove-Item -Path $tempExtract -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Upgrade complete."
exit 0