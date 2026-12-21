<#
.SYNOPSIS
Installs the NovaIvr.Engine Windows service.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaIvr.Engine",
    [string]$ServiceAccount = "NT AUTHORITY\NETWORK SERVICE",
    [System.Security.SecureString]$ServiceAccountPassword,
    [switch]$AllowAnyRemote,
    [switch]$AllowLocalSystem,
    [switch]$DelayedAutoStart,
    [switch]$Start,
    [switch]$Strict
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot 'NovaIvrCommon.ps1')

function Write-Info { param([string]$Message) Write-Host $Message }
function Write-Fail { param([string]$Message) Write-Error $Message }

# Admin check
$principal = Get-AdminPrincipal
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Fail "This script must run as Administrator."
    exit 1
}

# LocalSystem guard
$normalizedAccount = $ServiceAccount.Trim()
if ($normalizedAccount -eq 'NT AUTHORITY\SYSTEM' -or $normalizedAccount -eq 'LocalSystem') {
    if (-not $AllowLocalSystem) {
        Write-Fail "Refusing to install as LocalSystem. Pass -AllowLocalSystem to override."
        exit 1
    }
}

$sourceRoot = Split-Path -Parent $PSScriptRoot

# Refuse an overlapping package and install folder before anything is changed.
$folderRelation = Get-FolderRelation -PathA $sourceRoot -PathB $InstallPath
if ($folderRelation -eq 'Same') {
    Write-Fail "The source folder '$sourceRoot' is the same as the install folder '$InstallPath'. Run Install.ps1 from the package folder, not from the install folder."
    exit 1
}
if ($folderRelation -eq 'SourceInsideTarget') {
    Write-Fail "The source folder '$sourceRoot' is inside the install folder '$InstallPath'. Run Install.ps1 from the package folder, not from inside the install folder."
    exit 1
}
if ($folderRelation -eq 'TargetInsideSource') {
    Write-Fail "The install folder '$InstallPath' is inside the source folder '$sourceRoot'. Copying would copy the folder into itself. Choose an install folder outside the package folder."
    exit 1
}

$exeName = "NovaIvr.Engine.exe"
$exePath = Join-Path $InstallPath $exeName
$serviceName = "NovaIvrEngine"
$newInstallStartType = Get-NewInstallStartType

# WhatIf settings source
$settingsPathForRead = Join-Path $InstallPath "appsettings.json"
if (-not (Test-Path $settingsPathForRead)) {
    $settingsPathForRead = Join-Path $sourceRoot "appsettings.json"
}
$settingsInfo = Get-EngineSettings -Folder (Split-Path -Parent $settingsPathForRead)

# Logon right check (read-only)
$rightStatus = Test-ServiceLogonRight -Account $normalizedAccount
if ($rightStatus -ne 'Granted') {
    $msg = "The account '$normalizedAccount' may not have the 'Log on as a service' right (status: $rightStatus). Grant it manually: secpol.msc -> Local Policies -> User Rights Assignment -> Log on as a service, add the account, then restart the service. No security policy was changed by this script."
    if ($Strict) {
        Write-Fail $msg
        exit 1
    } else {
        Write-Host "WARNING: $msg"
    }
}

# Event log source
if ($PSCmdlet.ShouldProcess("NovaIvrEngine", "Create event log source")) {
    if (-not [System.Diagnostics.EventLog]::SourceExists("NovaIvrEngine")) {
        [System.Diagnostics.EventLog]::CreateEventSource("NovaIvrEngine", "Application")
    }
}

# Refuse to install over a running service before touching any files.
$existingServiceEarly = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existingServiceEarly) {
    $earlyStatus = $existingServiceEarly.Status.ToString()
    if (Test-ServiceBlocksInstall -Status $earlyStatus) {
        $blockMessage = "The service is running. Use Upgrade.ps1 to update an installed engine, or stop the service first."
        if ($WhatIfPreference) {
            Write-Host "NOTE: $blockMessage"
        } else {
            Write-Fail $blockMessage
            exit 1
        }
    }
}

# Copy files (preserve items)
if ($PSCmdlet.ShouldProcess($InstallPath, "Copy engine files")) {
    if (-not (Test-Path $InstallPath)) {
        New-Item -ItemType Directory -Path $InstallPath -Force | Out-Null
    }

    $allItems = Get-ChildItem -Path $sourceRoot -Recurse -Force
    foreach ($item in $allItems) {
        $relative = $item.FullName.Substring($sourceRoot.Length).TrimStart('\')
        if ([string]::IsNullOrEmpty($relative)) { continue }
        $target = Join-Path $InstallPath $relative

        if ($item.PSIsContainer) {
            if (-not (Test-Path $target)) {
                New-Item -ItemType Directory -Path $target -Force | Out-Null
            }
            continue
        }

        if ((Test-IsPreservedItem -RelativePath $relative) -and (Test-Path $target)) {
            continue
        }

        $parent = Split-Path -Parent $target
        if (-not (Test-Path $parent)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        Copy-Item -Path $item.FullName -Destination $target -Force
    }
}

# Create Recordings and logs folders
if ($PSCmdlet.ShouldProcess($InstallPath, "Create Recordings and logs folders")) {
    foreach ($folder in @('Recordings', 'logs')) {
        $p = Join-Path $InstallPath $folder
        if (-not (Test-Path $p)) {
            New-Item -ItemType Directory -Path $p -Force | Out-Null
        }
    }
}

# Service account credential (password only if given)
$passwordPlain = $null
if ($null -ne $ServiceAccountPassword) {
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($ServiceAccountPassword)
    try {
        $passwordPlain = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
    } finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

# Existing service?
$existingService = Get-Service -Name $serviceName -ErrorAction SilentlyContinue

if ($existingService) {
    $serviceStatus = $existingService.Status.ToString()
    if (Test-ServiceBlocksInstall -Status $serviceStatus) {
        $blockMessage = "The service is running. Use Upgrade.ps1 to update an installed engine, or stop the service first."
        if ($WhatIfPreference) {
            Write-Host "NOTE: $blockMessage"
        } else {
            Write-Fail $blockMessage
            exit 1
        }
    }

    # Determine current state
    $qc = & sc.exe qc $serviceName 2>&1
    $currentBin = ($qc | Where-Object { $_ -match 'BINARY_PATH_NAME' } | Select-Object -First 1)
    $currentObj = ($qc | Where-Object { $_ -match 'SERVICE_START_NAME' } | Select-Object -First 1)

    $needUpdate = $false
    if ($null -eq $currentBin -or -not ($currentBin -match [regex]::Escape($exePath))) { $needUpdate = $true }
    if ($null -eq $currentObj -or -not ($currentObj -match [regex]::Escape($normalizedAccount))) { $needUpdate = $true }

    if ($needUpdate) {
        if ($PSCmdlet.ShouldProcess($serviceName, "Update service configuration")) {
            $configArgs = @('config', $serviceName, 'binPath=', "`"$exePath`"", 'DisplayName=', 'NovaIvr Engine')
            $startType = if ($DelayedAutoStart) { 'delayed-auto' } else { 'auto' }
            $configArgs += @('start=', $startType, 'obj=', $normalizedAccount)
            if ($null -ne $passwordPlain) {
                $configArgs += @('password=', $passwordPlain)
            }
            & sc.exe @configArgs | Out-Null
            Write-Info "Service '$serviceName' configuration updated."
        }
    } else {
        Write-Info "Service '$serviceName' already correct."
    }
} else {
    if ($PSCmdlet.ShouldProcess($serviceName, "Create service")) {
        # sc.exe create uses 'auto' (delayed-auto is set with sc config afterwards)
        $createArgs = @('create', $serviceName, 'binPath=', "`"$exePath`"", 'DisplayName=', 'NovaIvr Engine', 'start=', 'auto', 'obj=', $normalizedAccount)
        if ($null -ne $passwordPlain) {
            $createArgs += @('password=', $passwordPlain)
        }
        & sc.exe @createArgs | Out-Null
        & sc.exe config $serviceName start= $newInstallStartType | Out-Null

        Write-Info "Service '$serviceName' created."
    }
}

# Failure recovery: new installs only, and only when the reset period is not set yet.
if (-not $existingService) {
    if ($PSCmdlet.ShouldProcess($serviceName, "Set failure recovery")) {
        $failureQuery = (& sc.exe qfailure $serviceName 2>&1) -join "`n"
        if (Test-NeedRecoveryReset -FailureConfig $failureQuery) {
            & sc.exe @(Get-RecoveryFailureArgs -ServiceName $serviceName) | Out-Null
        }
    }
}

# Firewall rules
$remote = ""
if ($settingsInfo.Peers.Count -eq 0) {
    if ($AllowAnyRemote) { $remote = "Any" }
} else {
    $remote = ($settingsInfo.Peers -join ",")
}

if ($remote -ne "") {
    if ($PSCmdlet.ShouldProcess("firewall", "Add firewall rules")) {
        $ruleSip = "NovaIvrEngine-SIP"
        $ruleRtp = "NovaIvrEngine-RTP"
        & netsh advfirewall firewall delete rule name="$ruleSip" | Out-Null
        & netsh advfirewall firewall delete rule name="$ruleRtp" | Out-Null
        & netsh advfirewall firewall add rule name="$ruleSip" dir=in action=allow protocol=UDP localport=$($settingsInfo.SipPort) remoteip=$remote | Out-Null
        & netsh advfirewall firewall add rule name="$ruleRtp" dir=in action=allow protocol=UDP localport="$($settingsInfo.RtpPortStart)-$($settingsInfo.RtpPortEnd)" remoteip=$remote | Out-Null
        Write-Info "Firewall rules added: $ruleSip, $ruleRtp (remote: $remote)."
    }
} else {
    Write-Info "No allowedPeers configured and -AllowAnyRemote not set; skipping firewall rules."
}

# ACLs
if ($PSCmdlet.ShouldProcess($InstallPath, "Grant service account permissions")) {
    $rec = Join-Path $InstallPath "Recordings"
    $log = Join-Path $InstallPath "logs"
    & icacls $rec /grant "${normalizedAccount}:(OI)(CI)M" | Out-Null
    & icacls $log /grant "${normalizedAccount}:(OI)(CI)M" | Out-Null
    & icacls $InstallPath /grant "${normalizedAccount}:(OI)(CI)RX" | Out-Null
}

# WhatIf printing
if ($WhatIfPreference) {
    Write-Host "WhatIf: SIP port $($settingsInfo.SipPort), RTP $($settingsInfo.RtpPortStart)-$($settingsInfo.RtpPortEnd), peers: $($settingsInfo.Peers -join ',')"
    Write-Host "WhatIf: service $serviceName -> $exePath (account $normalizedAccount)"
    Write-Host "WhatIf: service start type: $newInstallStartType"
    Write-Host "WhatIf: recovery reset: 86400 s (set on new installs only when not already set)"
}

# Start service if requested
if ($Start) {
    if ($PSCmdlet.ShouldProcess($serviceName, "Start service")) {
        & sc.exe start $serviceName | Out-Null
        Write-Info "Service '$serviceName' started."
    }
}

Write-Host ""
Write-Host "SQL connection string: provide it to the service in one of these ways:"
Write-Host "  1) Machine-level environment variable (run as Administrator):"
Write-Host "       setx /M NOVAIVR_CONNECTION_STRING ""<your connection string>"""
Write-Host "     then restart the service."
Write-Host "  2) Create appsettings.local.json next to the exe with a connectionString property."
Write-Host "Integrated Security uses the service account, which needs the SQL login and the rights from sql\ivr-engine-permissions.sql."
Write-Host ""
Write-Host "Install complete."
exit 0