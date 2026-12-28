<#
.SYNOPSIS
Installs the Nova.Portal Windows service (NovaPortal).

.DESCRIPTION
Copies the published files, creates the service with delayed automatic start and recovery, and
grants the service account access to the data folder. It does not open a firewall port and it
does not create the local group or the emergency account: it prints the commands for the owner.
Run with -WhatIf first.

.PARAMETER InstallPath
Folder that holds the published files.

.PARAMETER ServiceAccount
Account the service runs as. NETWORK SERVICE by default. A LOCAL account is needed for the
emergency path; that account is a member of the local emergency group, not the service account.

.PARAMETER DataFolder
The portal data folder. Default: %ProgramData%\NovaPortal.

.PARAMETER CertificateThumbprint
Thumbprint of the certificate in LocalMachine\My. The script prints the private key permission
command for the service account.

.PARAMETER Start
Start the service after it is created or updated.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallPath = "C:\NovaPortal",
    [string]$ServiceAccount = "NT AUTHORITY\NETWORK SERVICE",
    [System.Security.SecureString]$ServiceAccountPassword,
    [string]$DataFolder = (Join-Path $env:ProgramData "NovaPortal"),
    [string]$CertificateThumbprint = "",
    [switch]$Start
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Info { param([string]$Message) Write-Host $Message }
function Write-Fail { param([string]$Message) Write-Error $Message }

$serviceName = "NovaPortal"
$displayName = "NOVA Portal"
$exeName = "Nova.Portal.exe"
$account = $ServiceAccount.Trim()
$sourceRoot = Split-Path -Parent $PSScriptRoot
$exePath = Join-Path $InstallPath $exeName

$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object System.Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Fail "This script must run as Administrator."
    exit 1
}

if ($account -eq "NT AUTHORITY\SYSTEM" -or $account -eq "LocalSystem") {
    Write-Fail "Refusing to install as LocalSystem. Use NETWORK SERVICE or a dedicated account."
    exit 1
}

$sourceKey = [System.IO.Path]::GetFullPath($sourceRoot).TrimEnd('\')
$targetKey = [System.IO.Path]::GetFullPath($InstallPath).TrimEnd('\')
if ([string]::Equals($sourceKey, $targetKey, [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Fail "The package folder and the install folder are the same. Run Install.ps1 from the package folder."
    exit 1
}

$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne "Stopped" -and -not $WhatIfPreference) {
    Write-Fail "The service is running. Stop it before you install a new version."
    exit 1
}

if (-not (Test-Path (Join-Path $sourceRoot $exeName))) {
    Write-Fail "The package folder does not contain $exeName. Publish the portal first."
    exit 1
}

# Copy the files (the data folder is elsewhere, so nothing of the owner is overwritten).
if ($PSCmdlet.ShouldProcess($InstallPath, "Copy portal files")) {
    if (-not (Test-Path $InstallPath)) {
        New-Item -ItemType Directory -Path $InstallPath -Force | Out-Null
    }

    foreach ($item in (Get-ChildItem -Path $sourceRoot -Recurse -Force -File)) {
        $relative = $item.FullName.Substring($sourceRoot.Length).TrimStart('\')
        $target = Join-Path $InstallPath $relative
        $parent = Split-Path -Parent $target
        if (-not (Test-Path $parent)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        Copy-Item -Path $item.FullName -Destination $target -Force
    }
    Write-Info "Files copied to $InstallPath."
}

if ($PSCmdlet.ShouldProcess($DataFolder, "Create the data folder")) {
    foreach ($folder in @($DataFolder, (Join-Path $DataFolder "logs"))) {
        if (-not (Test-Path $folder)) {
            New-Item -ItemType Directory -Path $folder -Force | Out-Null
        }
    }
    Write-Info "Data folder: $DataFolder."
}

# Service account password (only when one is given).
$passwordPlain = $null
if ($null -ne $ServiceAccountPassword) {
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($ServiceAccountPassword)
    try {
        $passwordPlain = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
    }
    finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

if ($existing) {
    if ($PSCmdlet.ShouldProcess($serviceName, "Update the service configuration")) {
        $configArgs = @("config", $serviceName, "binPath=", "`"$exePath`"", "start=", "delayed-auto", "obj=", $account)
        if ($null -ne $passwordPlain) {
            $configArgs += @("password=", $passwordPlain)
        }
        & sc.exe @configArgs | Out-Null
        Write-Info "Service '$serviceName' configuration updated."
    }
}
else {
    if ($PSCmdlet.ShouldProcess($serviceName, "Create the service")) {
        $createArgs = @("create", $serviceName, "binPath=", "`"$exePath`"", "DisplayName=", $displayName, "start=", "auto", "obj=", $account)
        if ($null -ne $passwordPlain) {
            $createArgs += @("password=", $passwordPlain)
        }
        & sc.exe @createArgs | Out-Null
        & sc.exe config $serviceName start= delayed-auto | Out-Null
        Write-Info "Service '$serviceName' created with delayed automatic start."
    }
}

# Recovery: restart after 60 seconds, then 60 seconds, then 300 seconds.
if ($PSCmdlet.ShouldProcess($serviceName, "Set failure recovery")) {
    & sc.exe failure $serviceName reset= 86400 actions= restart/60000/restart/60000/restart/300000 | Out-Null
    Write-Info "Recovery set: restart/60000, restart/60000, restart/300000."
}

if ($PSCmdlet.ShouldProcess($DataFolder, "Restrict the data folder ACL")) {
    # Grant explicit entries FIRST, then remove inherited Users/Authenticated Users,
    # so the service never loses access while inheritance is being removed.
    & icacls $DataFolder /grant "SYSTEM:(OI)(CI)F" | Out-Null
    & icacls $DataFolder /grant "Administrators:(OI)(CI)F" | Out-Null
    & icacls $DataFolder /grant "${account}:(OI)(CI)M" | Out-Null
    & icacls $DataFolder /inheritance:r | Out-Null
    & icacls $DataFolder /remove "Users" "Authenticated Users" 2>$null | Out-Null
    Write-Info "Data folder restricted: SYSTEM and Administrators full control, $account Modify, no Users/Authenticated Users."
}

if ($WhatIfPreference) {
    Write-Host "WhatIf: service $serviceName -> $exePath (account $account, delayed-auto)"
    Write-Host "WhatIf: data folder $DataFolder"
    Write-Host "WhatIf: recovery reset 86400 s, actions restart/60000/restart/60000/restart/300000"
    Write-Host "WhatIf: no firewall rule, no local group and no local account would be created"
}

if ($CertificateThumbprint -ne "") {
    Write-Host ""
    Write-Host "Certificate private key: give the service account read access, for example:"
    Write-Host "  certlm.msc -> Personal -> Certificates -> the certificate -> All Tasks -> Manage Private Keys"
    Write-Host "  add '$account' with Read permission"
    Write-Host "Then set CertificateThumbprint in $DataFolder\settings.json."
}

Write-Host ""
Write-Host "Manual steps for the owner (this script does not do them):"
Write-Host "  1. Firewall rule:"
Write-Host "       netsh advfirewall firewall add rule name=`"NovaPortal-HTTPS`" dir=in action=allow protocol=TCP localport=8443"
Write-Host "  2. Local emergency group:"
Write-Host "       net localgroup NovaPortalAdmins /add"
Write-Host "  3. Local emergency account (you are asked for its password):"
Write-Host "       net user <emergency-account> * /add"
Write-Host "       net localgroup NovaPortalAdmins <emergency-account> /add"
Write-Host "  4. SPN: the machine account registers HTTP/<computer-name> automatically."
Write-Host "     Check it with: setspn -Q HTTP/<computer-name>"
Write-Host "     Add a DNS alias SPN only when one is missing: setspn -A HTTP/<alias> <service-account>"
Write-Host "  5. First run: on the server console, sign in at http://localhost:8443 as a local administrator (https when a certificate is configured)."

if ($Start) {
    if ($PSCmdlet.ShouldProcess($serviceName, "Start the service")) {
        & sc.exe start $serviceName | Out-Null
        Write-Info "Service '$serviceName' started."
    }
}

if (-not $WhatIfPreference) {
    Write-Host ""
    Write-Host "Install complete."
}
exit 0
