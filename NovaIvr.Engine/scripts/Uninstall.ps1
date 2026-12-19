<#
.SYNOPSIS
Uninstalls the NovaIvr.Engine Windows service.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaIvr.Engine",
    [switch]$RemoveEventLogSource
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

# WhatIf: print what would be removed
Write-Host "What would be removed:"
Write-Host "  - Service: $serviceName"
Write-Host "  - Firewall rules: NovaIvrEngine-SIP, NovaIvrEngine-RTP"
if ($RemoveEventLogSource) {
    Write-Host "  - Event log source: NovaIvrEngine"
}
Write-Host "What is kept:"
Write-Host "  - Install folder: $InstallPath"
Write-Host "  - Recordings, logs, appsettings.json, appsettings.local.json"

# Stop and delete service
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        if ($PSCmdlet.ShouldProcess($serviceName, "Stop service")) {
            Stop-Service -Name $serviceName -Force
        }
    }
    if ($PSCmdlet.ShouldProcess($serviceName, "Delete service")) {
        & sc.exe delete $serviceName | Out-Null
        Write-Info "Service '$serviceName' deleted."
    }
} else {
    Write-Info "Service '$serviceName' not found."
}

# Firewall rules (exact names)
if ($PSCmdlet.ShouldProcess("firewall", "Remove firewall rules")) {
    & netsh advfirewall firewall delete rule name="NovaIvrEngine-SIP" | Out-Null
    & netsh advfirewall firewall delete rule name="NovaIvrEngine-RTP" | Out-Null
    Write-Info "Firewall rules removed."
}

# Event log source (optional)
if ($RemoveEventLogSource) {
    if ($PSCmdlet.ShouldProcess("NovaIvrEngine", "Remove event log source")) {
        if ([System.Diagnostics.EventLog]::SourceExists("NovaIvrEngine")) {
            [System.Diagnostics.EventLog]::DeleteEventSource("NovaIvrEngine")
            Write-Info "Event log source removed."
        }
    }
}

Write-Host "Uninstall complete. Files in $InstallPath were left in place."
exit 0