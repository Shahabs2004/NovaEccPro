<#
.SYNOPSIS
Installs the NovaIvr.Engine Windows service.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaIvr.Engine",
    [string]$ServiceAccount = "NT AUTHORITY\NETWORK SERVICE",
    [System.Security.SecureString]$ServiceAccountPassword,
    [switch]$AllowAnyRemote
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Info { param([string]$Message) Write-Host $Message }
function Write-Fail { param([string]$Message) Write-Error $Message }

# Admin check
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Fail "This script must run as Administrator."
    exit 1
}

$sourceRoot = Split-Path -Parent $PSScriptRoot
$exeName = "NovaIvr.Engine.exe"
$exePath = Join-Path $InstallPath $exeName

# Copy files
if ($PSCmdlet.ShouldProcess($InstallPath, "Copy engine files")) {
    if (-not (Test-Path $InstallPath)) {
        New-Item -ItemType Directory -Path $InstallPath -Force | Out-Null
    }
    # Copy everything from the package root except the scripts folder content is included.
    Get-ChildItem -Path $sourceRoot -Recurse -Force | ForEach-Object {
        $relative = $_.FullName.Substring($sourceRoot.Length).TrimStart('\')
        if ($relative -eq "") { return }
        $target = Join-Path $InstallPath $relative
        if ($_.PSIsContainer) {
            if (-not (Test-Path $target)) { New-Item -ItemType Directory -Path $target -Force | Out-Null }
        } else {
            $parent = Split-Path -Parent $target
            if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            Copy-Item -Path $_.FullName -Destination $target -Force
        }
    }
}

# Event log source
if ($PSCmdlet.ShouldProcess("NovaIvrEngine", "Create event log source")) {
    if (-not [System.Diagnostics.EventLog]::SourceExists("NovaIvrEngine")) {
        [System.Diagnostics.EventLog]::CreateEventSource("NovaIvrEngine", "Application")
    }
}

# Read settings
$settingsPath = Join-Path $InstallPath "appsettings.json"
$settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
$sipPort = [int]$settings.sipPort
$rtpStart = [int]$settings.rtpPortStart
$rtpEnd = [int]$settings.rtpPortEnd
$peers = @()
if ($settings.allowedPeers) { $peers = @($settings.allowedPeers) }

# Firewall remote address
$remote = ""
if ($peers.Count -eq 0) {
    if ($AllowAnyRemote) { $remote = "Any" } else { $remote = "" }
} else {
    $remote = ($peers -join ",")
}

# Service account credential
if ([string]::IsNullOrWhiteSpace($ServiceAccountPassword)) {
    $credPassword = New-Object System.Security.SecureString
} else {
    $credPassword = $ServiceAccountPassword
}
$credential = New-Object System.Management.Automation.PSCredential($ServiceAccount, $credPassword)

# Create service
$serviceName = "NovaIvrEngine"
$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Info "Service already exists; ensuring it is stopped."
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    }
} else {
    if ($PSCmdlet.ShouldProcess($serviceName, "Create service")) {
        New-Service -Name $serviceName -BinaryPathName "`"$exePath`"" -DisplayName "NovaIvr Engine" -StartupType Automatic -Credential $credential | Out-Null
    }
}

# Check logon right by trying to start
if ($PSCmdlet.ShouldProcess($serviceName, "Validate service account")) {
    try {
        Start-Service -Name $serviceName -ErrorAction Stop
        Start-Sleep -Seconds 2
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    } catch {
        $msg = $_.Exception.Message
        if ($msg -match "logon|1069|access is denied") {
            # remove service
            sc.exe delete $serviceName | Out-Null
            Write-Fail "The account '$ServiceAccount' is missing the 'Log on as a service' right. Grant it via Local Security Policy (secpol.msc) -> Local Policies -> User Rights Assignment -> Log on as a service, then re-run the install. No registry or security policy was changed by this script."
            exit 1
        } else {
            Write-Host "Service start returned: $msg"
        }
    }
}

# Firewall rules
if ($remote -ne "") {
    if ($PSCmdlet.ShouldProcess("firewall", "Add firewall rules")) {
        $ruleSip = "NovaIvrEngine SIP"
        $ruleRtp = "NovaIvrEngine RTP"
        netsh advfirewall firewall delete rule name="$ruleSip" | Out-Null
        netsh advfirewall firewall delete rule name="$ruleRtp" | Out-Null
        netsh advfirewall firewall add rule name="$ruleSip" dir=in action=allow protocol=UDP localport=$sipPort remoteip=$remote | Out-Null
        netsh advfirewall firewall add rule name="$ruleRtp" dir=in action=allow protocol=UDP localport="$rtpStart-$rtpEnd" remoteip=$remote | Out-Null
    }
} else {
    Write-Host "No allowedPeers configured and -AllowAnyRemote not set; skipping firewall rule."
}

Write-Host "Install complete. Service 'NovaIvrEngine' installed."
exit 0