<#
.SYNOPSIS
Uninstalls the NovaIvr.Engine Windows service.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaIvr.Engine"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$serviceName = "NovaIvrEngine"

# Admin check
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "This script must run as Administrator."
    exit 1
}

# Stop and delete service
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        if ($PSCmdlet.ShouldProcess($serviceName, "Stop service")) {
            Stop-Service -Name $serviceName -Force
        }
    }
    if ($PSCmdlet.ShouldProcess($serviceName, "Delete service")) {
        sc.exe delete $serviceName | Out-Null
    }
}

# Firewall rules
if ($PSCmdlet.ShouldProcess("firewall", "Remove firewall rules")) {
    netsh advfirewall firewall delete rule name="NovaIvrEngine SIP" | Out-Null
    netsh advfirewall firewall delete rule name="NovaIvrEngine RTP" | Out-Null
}

# Event log source
if ($PSCmdlet.ShouldProcess("NovaIvrEngine", "Remove event log source")) {
    if ([System.Diagnostics.EventLog]::SourceExists("NovaIvrEngine")) {
        [System.Diagnostics.EventLog]::DeleteEventSource("NovaIvrEngine")
    }
}

Write-Host "Uninstall complete. Files in $InstallPath were left in place."
exit 0