<#
.SYNOPSIS
Shared helpers for the NovaIvr.Engine install, upgrade and uninstall scripts.
#>

Set-StrictMode -Version Latest

function Test-IsPreservedItem
{
    param([Parameter(Mandatory = $true)][string]$RelativePath)

    $parts = $RelativePath -split '\\'
    $first = $parts[0]

    if ($parts.Count -eq 1 -and ($first -eq 'appsettings.json' -or $first -eq 'appsettings.local.json'))
    {
        return $true
    }

    if ($first -in @('Recordings', 'logs', 'Audio', 'keep'))
    {
        return $true
    }

    return $false
}

function Test-IsOwnerFile
{
    param(
        [Parameter(Mandatory = $true)][string]$RelativePath,
        [Parameter(Mandatory = $true)][string[]]$PackageFiles
    )

    $parts = $RelativePath -split '\\'
    if ($parts.Count -ne 1) { return $false }
    if (-not $parts[0].EndsWith('.json', [System.StringComparison]::OrdinalIgnoreCase)) { return $false }
    if ($parts[0].EndsWith('.deps.json', [System.StringComparison]::OrdinalIgnoreCase)) { return $false }
    if ($parts[0].EndsWith('.runtimeconfig.json', [System.StringComparison]::OrdinalIgnoreCase)) { return $false }
    if ($PackageFiles -contains $RelativePath) { return $false }
    return $true
}

function Get-NewInstallStartType
{
    # New installs use delayed automatic start so SQL, the network and AD can come up first.
    return 'delayed-auto'
}

function Test-NeedRecoveryReset
{
    param([string]$FailureConfig)

    if ([string]::IsNullOrWhiteSpace($FailureConfig))
    {
        return $true
    }

    $match = [regex]::Match($FailureConfig, 'RESET_PERIOD\s*:\s*(\d+)')
    if ($match.Success)
    {
        return ([int]$match.Groups[1].Value -le 0)
    }

    return $true
}

function Get-RecoveryFailureArgs
{
    param([Parameter(Mandatory = $true)][string]$ServiceName)

    return @('failure', $ServiceName, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/300000')
}

function Get-EngineSettings
{
    param([Parameter(Mandatory = $true)][string]$Folder)

    $path = Join-Path $Folder 'appsettings.json'
    $sipPort = 5060
    $rtpStart = 20000
    $rtpEnd = 20100
    $peers = @()

    if (Test-Path $path)
    {
        try
        {
            $settings = Get-Content -Path $path -Raw | ConvertFrom-Json
            if ($null -ne $settings.sipPort) { $sipPort = [int]$settings.sipPort }
            if ($null -ne $settings.rtpPortStart) { $rtpStart = [int]$settings.rtpPortStart }
            if ($null -ne $settings.rtpPortEnd) { $rtpEnd = [int]$settings.rtpPortEnd }
            if ($null -ne $settings.allowedPeers) { $peers = @($settings.allowedPeers) }
        }
        catch
        {
            # Fall back to defaults; the caller reports the problem.
        }
    }

    return @{
        SipPort = $sipPort
        RtpPortStart = $rtpStart
        RtpPortEnd = $rtpEnd
        Peers = $peers
    }
}

function Resolve-ServiceAccountSid
{
    param([Parameter(Mandatory = $true)][string]$Account)

    try
    {
        $nt = New-Object System.Security.Principal.NTAccount($Account)
        $sid = $nt.Translate([System.Security.Principal.SecurityIdentifier])
        return $sid.Value
    }
    catch
    {
        return $null
    }
}

function Test-ServiceLogonRight
{
    param([Parameter(Mandatory = $true)][string]$Account)

    $sid = Resolve-ServiceAccountSid -Account $Account
    if ($null -eq $sid)
    {
        return 'Unknown'
    }

    $temp = Join-Path $env:TEMP ("novaivr-secedit-" + [Guid]::NewGuid().ToString('N') + ".cfg")
    try
    {
        $null = & secedit /export /cfg $temp /areas USER_RIGHTS 2>&1
        if (-not (Test-Path $temp))
        {
            return 'Unknown'
        }

        $line = Get-Content -Path $temp -ErrorAction SilentlyContinue |
            Where-Object { $_ -match 'SeServiceLogonRight' } |
            Select-Object -First 1

        if ($null -eq $line)
        {
            return 'Unknown'
        }

        # secedit lines look like: SeServiceLogonRight = *S-1-5-20,*S-1-5-19
        $rightSide = ($line -split '=', 2)[1]
        $granted = @()
        foreach ($token in ($rightSide -split ','))
        {
            $token = $token.Trim()
            if ($token.StartsWith('*'))
            {
                $granted += $token.TrimStart('*')
            }
        }

        if ($granted -contains $sid)
        {
            return 'Granted'
        }

        return 'Missing'
    }
    catch
    {
        return 'Unknown'
    }
    finally
    {
        if (Test-Path $temp)
        {
            Remove-Item -Path $temp -Force -ErrorAction SilentlyContinue -WhatIf:$false
        }
    }
}

function Get-AdminPrincipal
{
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    return New-Object System.Security.Principal.WindowsPrincipal($identity)
}

function Compare-AppSettingsKeys
{
    param(
        [Parameter(Mandatory = $true)][string]$PackageFile,
        [Parameter(Mandatory = $true)][string]$OwnerFile
    )

    $package = Get-Content -Path $PackageFile -Raw | ConvertFrom-Json
    $owner = Get-Content -Path $OwnerFile -Raw | ConvertFrom-Json

    $packageNames = @($package.PSObject.Properties | ForEach-Object { $_.Name } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $ownerNames = @($owner.PSObject.Properties | ForEach-Object { $_.Name } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })

    $missing = @()
    foreach ($name in $packageNames)
    {
        if ($ownerNames -notcontains $name)
        {
            $isSecret = $name -match 'connection|password|secret|key'
            if ($isSecret)
            {
                $missing += $name
            }
            else
            {
                $missing += "$name = $($package.$name)"
            }
        }
    }

    $extra = @()
    foreach ($name in $ownerNames)
    {
        if ($packageNames -notcontains $name)
        {
            $extra += $name
        }
    }

    return [PSCustomObject]@{
        MissingInOwner = $missing
        ExtraInOwner   = $extra
    }
}

function Test-ServiceBlocksInstall
{
    param([string]$Status)

    if ([string]::IsNullOrWhiteSpace($Status))
    {
        return $false
    }

    return ($Status -ne 'Stopped')
}

function ConvertTo-FolderKey
{
    param([Parameter(Mandatory = $true)][string]$Path)

    $normalized = $Path.Trim().Replace('/', '\')
    while ($normalized.Length -gt 1 -and $normalized.EndsWith('\'))
    {
        $normalized = $normalized.Substring(0, $normalized.Length - 1)
    }

    return $normalized
}

function Test-SameFolder
{
    param(
        [Parameter(Mandatory = $true)][string]$PathA,
        [Parameter(Mandatory = $true)][string]$PathB
    )

    $a = ConvertTo-FolderKey -Path $PathA
    $b = ConvertTo-FolderKey -Path $PathB
    return [string]::Equals($a, $b, [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-FolderRelation
{
    param(
        [Parameter(Mandatory = $true)][string]$PathA,
        [Parameter(Mandatory = $true)][string]$PathB
    )

    $a = ConvertTo-FolderKey -Path $PathA
    $b = ConvertTo-FolderKey -Path $PathB
    if ([string]::Equals($a, $b, [System.StringComparison]::OrdinalIgnoreCase))
    {
        return 'Same'
    }

    # The separator makes the check a folder boundary: C:\NovaIvr.Engine2 is not inside C:\NovaIvr.Engine.
    if ($a.StartsWith($b + '\', [System.StringComparison]::OrdinalIgnoreCase))
    {
        return 'SourceInsideTarget'
    }

    if ($b.StartsWith($a + '\', [System.StringComparison]::OrdinalIgnoreCase))
    {
        return 'TargetInsideSource'
    }

    return 'None'
}

function Write-AppSettingsKeyComparison
{
    param([Parameter(Mandatory = $true)]$Comparison)

    Write-Host "Keys in package but missing in owner's appsettings.json:"
    $missing = @($Comparison.MissingInOwner)
    if ($missing.Count -eq 0)
    {
        Write-Host '  (none)'
    }
    else
    {
        foreach ($entry in $missing)
        {
            Write-Host "  $entry"
        }
    }

    Write-Host "Keys in owner's appsettings.json not in package:"
    $extra = @($Comparison.ExtraInOwner)
    if ($extra.Count -eq 0)
    {
        Write-Host '  (none)'
    }
    else
    {
        foreach ($entry in $extra)
        {
            Write-Host "  $entry"
        }
    }
}
