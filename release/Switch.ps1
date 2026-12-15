param([Parameter(Mandatory=$true)][ValidateSet('Check','Enable','Restore')][string]$Action)
$ErrorActionPreference='Stop'
function Assert-Idle {
 if(Get-Process vrserver,vrmonitor,vrstartup,VRChat,RoyFingerSmoother,RoyFingerSmootherOwner3 -ErrorAction SilentlyContinue){throw 'Exit SteamVR, VRChat and both Roy apps including tray icons.'}
}
Assert-Idle
foreach($name in 'VR_PATHREG_OVERRIDE','VR_OVERRIDE','VR_ADDITIONAL_DRIVERS','VR_CONFIG_PATH','VR_LOG_PATH'){
 if([Environment]::GetEnvironmentVariable($name)){throw 'Unsupported OpenVR override.'}
}
$checker=Join-Path $PSScriptRoot 'preflight-read-only\Owner3Preflight.exe'
$preview=Join-Path $PSScriptRoot 'owner-driver\roy_finger_smoother_owner3'
$live=Join-Path $env:LOCALAPPDATA 'openvr\openvrpaths.vrpath'
$state=Join-Path $PSScriptRoot 'local-recovery'
$baseline=Join-Path $state 'before.json'
$sealFile=Join-Path $state 'seal.txt'
$context=& $checker context | ConvertFrom-Json
if($LASTEXITCODE -or !$context.ContextMatch){throw 'Account or folder mismatch.'}
function Read-Paths($file){Get-Content -LiteralPath $file -Encoding UTF8 -Raw|ConvertFrom-Json}
function Test-Phase($phase){
 Assert-Idle
 $snapshot=Join-Path $state (([guid]::NewGuid().ToString('N'))+'.json')
 Copy-Item -LiteralPath $live -Destination $snapshot
 $params=@('compare',$phase,$baseline,$snapshot,$stable,$preview)
 if($phase -ne 'Before'){$params+=$seal}
 $report=& $checker @params | ConvertFrom-Json
 if($LASTEXITCODE -or !$report.Match -or $report.Phase -ne $phase -or !$report.ReadOnly -or
    (Get-FileHash -LiteralPath $snapshot).Hash -ne (Get-FileHash -LiteralPath $live).Hash){throw "STOP $phase. Keep local-recovery. See START.md."}
 return $report.Seal
}
function Set-Driver($verb,$target){
 Assert-Idle
 & $tool $verb $target
 if($LASTEXITCODE){throw 'Registration failed. Keep the folder and run Restore.'}
}
if(Test-Path -LiteralPath $state){
 if((Get-Item -LiteralPath $state).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked state directory.'}
 if(!(Test-Path -LiteralPath $sealFile)){throw 'Incomplete check. Verify registration before proceeding.'}
 $seal=(Get-Content -LiteralPath $sealFile -Raw).Trim()
 if($seal -notmatch '^[0-9a-f]{64}$'){throw 'Invalid seal.'}
} else {
 if($Action -eq 'Restore'){throw 'No recovery record in this folder.'}
 $initial=Read-Paths $live
 $last=$initial.external_drivers[-1]
 if(!$last -or !(Test-Path -LiteralPath (Join-Path $last 'bin\win64\driver_roy_finger_smoother.dll'))){throw 'Stable Roy must be the last external driver. Do not reorder drivers.'}
 New-Item -Type Directory -Path $state | Out-Null
 Copy-Item -LiteralPath $live -Destination $baseline
 $stable=$last
 $seal=Test-Phase Before
 Set-Content -LiteralPath $sealFile -Value $seal -Encoding ASCII
}
$initial=Read-Paths $baseline
$stable=$initial.external_drivers[-1]
$tool=Join-Path $initial.runtime[0] 'bin\win64\vrpathreg.exe'
$current=Read-Paths $live
if($Action -eq 'Restore'){
 if($current.external_drivers -contains $stable){$null=Test-Phase Restored}
 else {
  if($current.external_drivers -contains $preview){
   $null=Test-Phase OwnerOnly
   Set-Driver removedriver $preview
  }
  $null=Test-Phase Removed
  Set-Driver adddriver $stable
  $null=Test-Phase Restored
 }
 Write-Host 'Stable registration verified. Restore your previous GUI auto-start preference.'
 return
}
$null=Test-Phase Restored
foreach($key in 'royfingersmoother.gui','royfingersmoother.publicpreview.gui'){
 $auto=Join-Path $initial.config[0] "vrappconfig\$key.vrappconfig"
 if((Test-Path -LiteralPath $auto) -and (Read-Paths $auto).autolaunch){throw 'Disable Roy GUI auto-start first, then exit SteamVR and both apps.'}
}
if($Action -eq 'Check'){Write-Host 'Registration check passed. No driver changed.';return}
try {
 $null=Test-Phase Restored
 Set-Driver removedriver $stable
 $null=Test-Phase Detached
 Set-Driver adddriver $preview
 $null=Test-Phase OwnerOnly
 Write-Host 'Preview registration verified. Run Start-Preview.cmd.'
} catch {
 Write-Warning 'Stop here. Keep this folder. Run Restore before starting SteamVR.'
 throw
}
