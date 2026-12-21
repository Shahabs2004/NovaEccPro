# Plain PowerShell tests for NovaIvrCommon.ps1. No Pester dependency.
# Exit code 0 on success, 1 on any failure.

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $scriptDir '..\NovaIvrCommon.ps1')

$failures = 0
function Fail([string]$msg) { Write-Host "FAIL: $msg" -ForegroundColor Red; $script:failures++ }
function Pass([string]$msg) { Write-Host "PASS: $msg" -ForegroundColor Green }

function Assert-Equal($actual, $expected, [string]$label) {
    if ($actual -ne $expected) { Fail "$label (expected '$expected', got '$actual')" } else { Pass $label }
}

function Assert-True($value, [string]$label) {
    if (-not $value) { Fail $label } else { Pass $label }
}

function Assert-False($value, [string]$label) {
    if ($value) { Fail $label } else { Pass $label }
}

# --- Compare-AppSettingsKeys ---
$tmp = Join-Path $env:TEMP 'novaivr-test-cmp'
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
New-Item -ItemType Directory -Path $tmp | Out-Null

$pkgPath = Join-Path $tmp 'pkg.json'
$ownPath = Join-Path $tmp 'own.json'

# new key in package reported with default
Set-Content -Path $pkgPath -Value '{"a":1,"b":2}'
Set-Content -Path $ownPath -Value '{"a":1}'
$r = Compare-AppSettingsKeys -PackageFile $pkgPath -OwnerFile $ownPath
if ($r.MissingInOwner -contains 'b = 2') { Pass 'Compare: new key reported with default' } else { Fail "Compare: new key missing ($($r.MissingInOwner -join ','))" }
if ($r.ExtraInOwner.Count -eq 0) { Pass 'Compare: no extra keys' } else { Fail 'Compare: unexpected extra' }

# extra owner key reported
Set-Content -Path $pkgPath -Value '{"a":1}'
Set-Content -Path $ownPath -Value '{"a":1,"c":3}'
$r = Compare-AppSettingsKeys -PackageFile $pkgPath -OwnerFile $ownPath
if ($r.ExtraInOwner -contains 'c') { Pass 'Compare: extra owner key reported' } else { Fail 'Compare: extra not reported' }
if ($r.MissingInOwner.Count -eq 0) { Pass 'Compare: no missing' } else { Fail 'Compare: unexpected missing' }

# identical files report nothing
Set-Content -Path $pkgPath -Value '{"a":1,"b":2}'
Set-Content -Path $ownPath -Value '{"a":1,"b":2}'
$r = Compare-AppSettingsKeys -PackageFile $pkgPath -OwnerFile $ownPath
if ($r.MissingInOwner.Count -eq 0 -and $r.ExtraInOwner.Count -eq 0) { Pass 'Compare: identical reports nothing' } else { Fail 'Compare: identical reported entries' }

# secret-looking key prints no value
Set-Content -Path $pkgPath -Value '{"dbPassword":"secret123"}'
Set-Content -Path $ownPath -Value '{}'
$r = Compare-AppSettingsKeys -PackageFile $pkgPath -OwnerFile $ownPath
$entry = $r.MissingInOwner | Where-Object { $_ -eq 'dbPassword' }
if ($entry) { Pass 'Compare: secret key name only' } else { Fail "Compare: secret entry wrong ($($r.MissingInOwner -join ','))" }
$joined = ($r.MissingInOwner -join ' ')
if ($joined -notmatch 'secret123') { Pass 'Compare: secret value not printed' } else { Fail 'Compare: secret value leaked' }

# invalid JSON in owner does not throw out of caller path
Set-Content -Path $pkgPath -Value '{"a":1}'
Set-Content -Path $ownPath -Value '{bad json'
$threw = $false
try { $r = Compare-AppSettingsKeys -PackageFile $pkgPath -OwnerFile $ownPath } catch { $threw = $true }
if ($threw) { Pass 'Compare: invalid owner JSON throws (caller catches)' } else { Fail 'Compare: invalid owner JSON did not throw' }

# --- Test-IsPreservedItem ---
Assert-True  (Test-IsPreservedItem 'appsettings.json') 'Preserved: appsettings.json'
Assert-True  (Test-IsPreservedItem 'appsettings.local.json') 'Preserved: appsettings.local.json'
Assert-True  (Test-IsPreservedItem 'Recordings\x.wav') 'Preserved: Recordings\x.wav'
Assert-True  (Test-IsPreservedItem 'logs\a.log') 'Preserved: logs\a.log'
Assert-True  (Test-IsPreservedItem 'Audio\a.wav') 'Preserved: Audio\a.wav'
Assert-True  (Test-IsPreservedItem 'keep\x') 'Preserved: keep\x'
Assert-False (Test-IsPreservedItem 'NovaIvr.Engine.dll') 'Not preserved: NovaIvr.Engine.dll'
Assert-False (Test-IsPreservedItem 'appsettings.Development.json') 'Not preserved: appsettings.Development.json (current design)'

# --- Test-IsOwnerFile and Get-EngineSettings ---
$pkgFiles = @('NovaIvr.Engine.dll','appsettings.json')
Assert-True  (Test-IsOwnerFile 'mysettings.json' $pkgFiles) 'OwnerFile: json not in package'
Assert-False (Test-IsOwnerFile 'appsettings.json' $pkgFiles) 'OwnerFile: package file excluded'
Assert-False (Test-IsOwnerFile 'NovaIvr.Engine.deps.json' $pkgFiles) 'OwnerFile: deps.json excluded'
Assert-False (Test-IsOwnerFile 'sub\x.json' $pkgFiles) 'OwnerFile: nested excluded'

$settingsFolder = Join-Path $tmp 'settings'
New-Item -ItemType Directory -Path $settingsFolder | Out-Null
Set-Content -Path (Join-Path $settingsFolder 'appsettings.json') -Value '{"sipPort":5070,"rtpPortStart":21000,"rtpPortEnd":21100,"allowedPeers":["10.0.0.0/24"]}'
$cfg = Get-EngineSettings -Folder $settingsFolder
Assert-Equal $cfg.SipPort 5070 'Settings: sipPort'
Assert-Equal $cfg.RtpPortStart 21000 'Settings: rtpPortStart'
Assert-Equal $cfg.RtpPortEnd 21100 'Settings: rtpPortEnd'
if ($cfg.Peers -contains '10.0.0.0/24') { Pass 'Settings: peers' } else { Fail 'Settings: peers' }

$emptyFolder = Join-Path $tmp 'empty'
New-Item -ItemType Directory -Path $emptyFolder | Out-Null
$def = Get-EngineSettings -Folder $emptyFolder
Assert-Equal $def.SipPort 5060 'Settings default: sipPort'
Assert-Equal $def.RtpPortStart 20000 'Settings default: rtpPortStart'
Assert-Equal $def.RtpPortEnd 20100 'Settings default: rtpPortEnd'

$brokenFolder = Join-Path $tmp 'broken'
New-Item -ItemType Directory -Path $brokenFolder | Out-Null
Set-Content -Path (Join-Path $brokenFolder 'appsettings.json') -Value '{bad json'
$brk = Get-EngineSettings -Folder $brokenFolder
Assert-Equal $brk.SipPort 5060 'Settings broken JSON: default sipPort'

# --- Test-ServiceBlocksInstall ---
Assert-False (Test-ServiceBlocksInstall 'Stopped') 'BlocksInstall: Stopped does not block'
Assert-True  (Test-ServiceBlocksInstall 'Running') 'BlocksInstall: Running blocks'
Assert-True  (Test-ServiceBlocksInstall 'StartPending') 'BlocksInstall: StartPending blocks'
Assert-False (Test-ServiceBlocksInstall '') 'BlocksInstall: empty (not exists) does not block'

# --- Test-SameFolder ---
# Upgrade.ps1 -PackageZip extracts the zip to a fresh %TEMP% folder, so the source folder is
# always different from the install folder there and the same-folder check is not needed.
Assert-False (Test-SameFolder 'C:\NovaPackages\NovaIvr.Engine-0.14.1-win-x64' 'C:\NovaIvr.Engine') 'SameFolder: separate package and install folders are not the same'
Assert-True  (Test-SameFolder 'C:\NovaIvr.Engine' 'C:\NovaIvr.Engine') 'SameFolder: identical paths are the same'
Assert-True  (Test-SameFolder 'C:\NovaIvr.Engine\' 'C:\NovaIvr.Engine') 'SameFolder: trailing backslash ignored'
Assert-True  (Test-SameFolder 'c:\novaivr.engine' 'C:\NovaIvr.Engine') 'SameFolder: mixed case ignored'
Assert-True  (Test-SameFolder 'C:/NovaIvr.Engine' 'C:\NovaIvr.Engine') 'SameFolder: forward slashes treated as backslashes'
Assert-True  (Test-SameFolder 'C:/NovaIvr.Engine/' 'C:\NovaIvr.Engine\') 'SameFolder: forward slash and trailing slash ignored'
Assert-False (Test-SameFolder 'C:\NovaIvr.Engine' 'C:\NovaIvr.Engine2') 'SameFolder: shared prefix is not the same folder'

# --- Get-FolderRelation ---
Assert-Equal (Get-FolderRelation 'C:\NovaIvr.Engine' 'C:\NovaIvr.Engine') 'Same' 'FolderRelation: identical folders'
Assert-Equal (Get-FolderRelation 'C:\NovaIvr.Engine\pkg' 'C:\NovaIvr.Engine') 'SourceInsideTarget' 'FolderRelation: package inside install'
Assert-Equal (Get-FolderRelation 'C:\NovaIvr.Engine' 'C:\NovaIvr.Engine\pkg') 'TargetInsideSource' 'FolderRelation: install inside package'
Assert-Equal (Get-FolderRelation 'C:\NovaIvr.Engine\pkg' 'C:\NovaIvr.Engine2') 'None' 'FolderRelation: sibling with shared prefix allowed'
Assert-Equal (Get-FolderRelation 'C:\NovaIvr.Engine2\pkg' 'C:\NovaIvr.Engine') 'None' 'FolderRelation: sibling prefix is not inside'
Assert-Equal (Get-FolderRelation 'C:\NovaIvr.Engine\pkg\' 'C:\NovaIvr.Engine') 'SourceInsideTarget' 'FolderRelation: trailing backslash on nested package'
Assert-Equal (Get-FolderRelation 'C:\NovaIvr.Engine' 'C:\NovaIvr.Engine\pkg\') 'TargetInsideSource' 'FolderRelation: trailing backslash on nested install'
Assert-Equal (Get-FolderRelation 'c:\novaivr.engine\pkg' 'C:\NovaIvr.Engine') 'SourceInsideTarget' 'FolderRelation: mixed case nested package'
Assert-Equal (Get-FolderRelation 'C:/NovaIvr.Engine' 'C:/NovaIvr.Engine/pkg/') 'TargetInsideSource' 'FolderRelation: forward slashes nested install'
Assert-Equal (Get-FolderRelation 'C:\No\Such\Pkg' 'C:\No\Such') 'SourceInsideTarget' 'FolderRelation: folders that do not exist yet'
Assert-Equal (Get-FolderRelation 'C:\No\Such' 'C:\No\Such\NewInstall') 'TargetInsideSource' 'FolderRelation: new install folder does not exist yet'
Assert-Equal (Get-FolderRelation 'C:\No\Such\Pkg' 'C:\No\Such\Pkg') 'Same' 'FolderRelation: same folder that does not exist yet'

# --- Write-AppSettingsKeyComparison ---
Set-Content -Path $pkgPath -Value '{"a":1}'
Set-Content -Path $ownPath -Value '{"a":1}'
$cmp = Compare-AppSettingsKeys -PackageFile $pkgPath -OwnerFile $ownPath
$cmpText = (Write-AppSettingsKeyComparison -Comparison $cmp 6>&1 | ForEach-Object { "$_" }) -join "`n"
if ($cmpText -match "Keys in package but missing in owner's appsettings\.json:") { Pass 'KeyCompare: missing heading printed' } else { Fail "KeyCompare: missing heading absent ($cmpText)" }
if ($cmpText -match "Keys in owner's appsettings\.json not in package:") { Pass 'KeyCompare: extra heading printed' } else { Fail "KeyCompare: extra heading absent ($cmpText)" }
$noneCount = ([regex]::Matches($cmpText, '\(none\)')).Count
Assert-Equal $noneCount 2 'KeyCompare: both empty lists print (none)'

Set-Content -Path $pkgPath -Value '{"a":1,"b":2}'
Set-Content -Path $ownPath -Value '{"a":1,"c":3}'
$cmp2 = Compare-AppSettingsKeys -PackageFile $pkgPath -OwnerFile $ownPath
$cmpText2 = (Write-AppSettingsKeyComparison -Comparison $cmp2 6>&1 | ForEach-Object { "$_" }) -join "`n"
if ($cmpText2 -match '(?m)^  b = 2$') { Pass 'KeyCompare: missing entry printed with default' } else { Fail "KeyCompare: missing entry absent ($cmpText2)" }
if ($cmpText2 -match '(?m)^  c$') { Pass 'KeyCompare: extra entry printed' } else { Fail "KeyCompare: extra entry absent ($cmpText2)" }
if ($cmpText2 -notmatch '\(none\)') { Pass 'KeyCompare: (none) not printed when lists have entries' } else { Fail 'KeyCompare: unexpected (none)' }

# --- Install / Upgrade start type and recovery ---
Assert-Equal (Get-NewInstallStartType) 'delayed-auto' 'Install: new installs use delayed-auto start type'
Assert-True (Test-NeedRecoveryReset -FailureConfig "SERVICE_NAME: NovaIvrEngine`n        RESET_PERIOD : 0 seconds`n") 'Recovery: reset not set -> set it'
Assert-False (Test-NeedRecoveryReset -FailureConfig "SERVICE_NAME: NovaIvrEngine`n        RESET_PERIOD : 86400 seconds`n") 'Recovery: reset already 86400 -> leave it'
Assert-True (Test-NeedRecoveryReset -FailureConfig '') 'Recovery: empty qfailure output -> set it'
$recArgs = Get-RecoveryFailureArgs -ServiceName 'NovaIvrEngine'
Assert-True ($recArgs -contains '86400') 'Recovery: args set reset 86400'
Assert-True ($recArgs -contains 'failure') 'Recovery: args use sc failure'
Assert-True (($recArgs -join ' ') -match 'restart/60000/restart/60000/restart/300000') 'Recovery: restart actions kept'

$scriptsRoot = Join-Path $scriptDir '..'
$installText = Get-Content -Path (Join-Path $scriptsRoot 'Install.ps1') -Raw
$upgradeText = Get-Content -Path (Join-Path $scriptsRoot 'Upgrade.ps1') -Raw
Assert-True ($installText -match 'WhatIf: service start type: \$newInstallStartType') 'Install WhatIf: start type line present'
Assert-True ($installText -match 'sc\.exe config \$serviceName start= \$newInstallStartType') 'Install: new service configured delayed-auto'
Assert-True ($installText -match 'Test-NeedRecoveryReset') 'Install: recovery reset checked before set'
Assert-False ($upgradeText -match 'sc\.exe|Set-Service|New-Service|delayed-auto') 'Upgrade: never changes the service start type'

Write-Host ''
if ($failures -eq 0) { Write-Host 'ALL CHECKS PASSED' -ForegroundColor Green; exit 0 } else { Write-Host "$failures CHECK(S) FAILED" -ForegroundColor Red; exit 1 }