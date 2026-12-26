<#
.SYNOPSIS
Uninstalls the Nova.Portal Windows service (NovaPortal).

.DESCRIPTION
Stops and deletes the service. It keeps the files, the settings and the audit logs. It does not
remove the firewall rule, the local group or the emergency account; the commands are printed.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaPortal",
    [string]$DataFolder = (Join-Path $env:ProgramData "NovaPortal")
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Info { param([string]$Message) Write-Host $Message }
function Write-Fail { param([string]$Message) Write-Error $Message }

$serviceName = "NovaPortal"

$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object System.Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Fail "This script must run as Administrator."
    exit 1
}

Write-Host "What will be removed:"
Write-Host "  - Service: $serviceName"
Write-Host "What is kept:"
Write-Host "  - Files: $InstallPath"
Write-Host "  - Settings and audit logs: $DataFolder"
Write-Host "Not touched (print only):"
Write-Host "  - Firewall rule NovaPortal-HTTPS"
Write-Host "  - Local group NovaPortalAdmins and the local emergency account"

$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        if ($PSCmdlet.ShouldProcess($serviceName, "Stop the service")) {
            Stop-Service -Name $serviceName -Force
        }
    }

    if ($PSCmdlet.ShouldProcess($serviceName, "Delete the service")) {
        & sc.exe delete $serviceName | Out-Null
        Write-Info "Service '$serviceName' deleted."
    }
}
else {
    Write-Info "Service '$serviceName' not found."
}

Write-Host ""
Write-Host "To remove the firewall rule by hand:"
Write-Host "  netsh advfirewall firewall delete rule name=\"NovaPortal-HTTPS\""
Write-Host "To remove the local group by hand (after you remove its members):"
Write-Host "  net localgroup NovaPortalAdmins /delete"
Write-Host ""
Write-Host "Uninstall complete. Files and data were left in place."
exit 0
