param(
 [Parameter(Mandatory=$true)][string]$Dotnet,
 [Parameter(Mandatory=$true)][string]$PackageSource,
 [Parameter(Mandatory=$true)][string]$CMake,
 [Parameter(Mandatory=$true)][string]$MinHookArchive,
 [Parameter(Mandatory=$true)][string]$PinnedHeaderRoot
)
$ErrorActionPreference='Stop'
$base=Join-Path $PSScriptRoot 'out'
if(((Get-Item -LiteralPath $PSScriptRoot).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Linked source root'}
New-Item -ItemType Directory -Path $base -Force | Out-Null
if((Get-Item -LiteralPath $base).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked build output'}
$run=Join-Path $base ('owner-'+[Guid]::NewGuid().ToString('N').Substring(0,10))
New-Item -ItemType Directory -Path $run | Out-Null
$pkg=Join-Path $run "RoyFingerSmoother-1.1.0-preview.1-win-x64"
$app=Join-Path $pkg 'app'
$native=Join-Path $run 'cpp'
$env:DOTNET_CLI_HOME=Join-Path $run 'cli-home'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
$env:NUGET_PACKAGES=Join-Path $run 'nuget'
function Verify($file,$sha){
 if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sha.ToLowerInvariant()){throw "Pinned dependency mismatch: $file"}
}
$arch=(Resolve-Path -LiteralPath $MinHookArchive).Path
Verify $arch 'fb886b8f88df6d5b1679590d78718b1294d88b032f5fed64c26f1026f5f7211f'
$mh=Join-Path $run 'minhook'
Expand-Archive -LiteralPath $arch -DestinationPath $mh
$hd=Join-Path $native 'third_party/include'
$null=New-Item -ItemType Directory -Path (Join-Path $hd 'nlohmann')
$op=Join-Path $PinnedHeaderRoot 'openvr_driver.h'
$js=Join-Path $PinnedHeaderRoot 'nlohmann/json.hpp'
Verify $op '2e3425f0db51c9918092f1e9eb59aad9da662d3f9d404ef66030c89b0d82e6ef'
Verify $js '9bea4c8066ef4a1c206b2be5a36302f8926f7fdc6087af5d20b417d0cf103ea6'
Copy-Item -LiteralPath $op -Destination $hd
Copy-Item -LiteralPath $js -Destination (Join-Path $hd 'nlohmann')
& $CMake -S (Join-Path $PSScriptRoot 'driver') -B $native -G 'Visual Studio 17 2022' -A x64 -DROY_SMOOTHER_PREVIEW=ON -DROY_SMOOTHER_OWNER=ON "-DFETCHCONTENT_SOURCE_DIR_MINHOOK=$mh" -DFETCHCONTENT_FULLY_DISCONNECTED=ON
if($LASTEXITCODE -ne 0){throw 'Native configure failed'}
& $CMake --build $native --config Release --parallel 3
if($LASTEXITCODE -ne 0){throw 'Native build failed'}
$libs=@(Get-ChildItem -LiteralPath $native -Recurse -Filter 'driver_roy_finger_smoother*.dll' -File | Where-Object { $_.FullName -match '\\bin\\win64\\' -and $_.FullName -notmatch '\\debug\\' })
if($libs.Count -ne 1){throw 'Expected exactly one compiled Windows driver'}
$dp=Split-Path -Parent (Split-Path -Parent $libs[0].Directory.FullName)
$manifest=Join-Path $dp 'driver.vrdrivermanifest'
$m=Get-Content -LiteralPath $manifest -Raw -Encoding utf8 | ConvertFrom-Json -ErrorAction Stop
if($m.name -notin @('roy_finger_smoother_owner3') -or $libs[0].Name -ne ('driver_'+$m.name+'.dll')){throw 'Native name and manifest disagree'}
$driver=Join-Path $pkg "owner-driver/$($m.name)"
$driverBin=Join-Path $driver 'bin/win64'
New-Item -ItemType Directory -Path $driverBin | Out-Null
Copy-Item -LiteralPath $manifest -Destination $driver
Copy-Item -LiteralPath $libs[0].FullName -Destination $driverBin
$feed=[System.Security.SecurityElement]::Escape((Resolve-Path -LiteralPath $PackageSource).Path)
$config=Join-Path $run 'NuGet.Config'
"<configuration><packageSources><clear/><add key='local' value='$feed'/></packageSources></configuration>" |
 Set-Content -LiteralPath $config -Encoding utf8
$prj=Join-Path $PSScriptRoot 'gui/RoyFingerSmoother.csproj'
$argsOwner=@('-p:RoyPreview=true','-p:RoyOwnerPreview=true','-p:NuGetAudit=false','-p:SelfContained=true','-p:Version=1.0.3-owner.3','-p:DebugType=None','-p:DebugSymbols=false')
& $Dotnet restore $prj --configfile $config -r win-x64 @argsOwner
if($LASTEXITCODE -ne 0){throw 'Owner restore failed'}
& $Dotnet publish $prj --no-restore -c Release -r win-x64 --self-contained true -o $app @argsOwner
if($LASTEXITCODE -ne 0){throw 'Owner publish failed'}
$exe=Join-Path $app 'RoyFingerSmootherOwner3.exe'
if(!(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath (Join-Path $app 'coreclr.dll'))){throw 'Expected self-contained owner app'}
$safeDir=Join-Path $pkg 'preflight-read-only'
New-Item -ItemType Directory -Path $safeDir | Out-Null
$checker=Join-Path $PSScriptRoot 'owner3-checker/Owner3Preflight.csproj'
& $Dotnet publish $checker --configfile $config -c Release -r win-x64 --self-contained true -o $safeDir -p:NuGetAudit=false
if($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $safeDir 'Owner3Preflight.exe'))){throw 'Checker publish failed'}
Copy-Item -Path "$PSScriptRoot/release/*" -Destination $pkg
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE'),(Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES.md') -Destination $pkg
$lic=Join-Path $pkg 'runtime-licenses'
New-Item -ItemType Directory -Path $lic | Out-Null
foreach($lib in 'microsoft.netcore.app.runtime.win-x64','microsoft.windowsdesktop.app.runtime.win-x64'){
 $inst=@(Get-ChildItem -LiteralPath (Join-Path $env:NUGET_PACKAGES $lib) -Directory)
 if($inst.Count -ne 1){throw "Expected one package version for $lib"}
 $ll=@(Get-ChildItem -LiteralPath $inst[0].FullName -File | Where-Object {$_.Name -match '^(LICENSE|THIRD.PARTY.NOTICES)($|[.]TXT$)'})
 if(!$ll){throw 'Runtime license not found'}
 foreach($f in $ll){Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $lic "$lib-$($inst[0].Name)-$($f.Name)")}
}
foreach($n in 'LICENSE.txt','ThirdPartyNotices.txt'){
 $f=Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $Dotnet).Path) $n
 Copy-Item -LiteralPath $f -Destination (Join-Path $lic "DOTNET-$n")
}
$all=@(Get-ChildItem -LiteralPath $pkg -Recurse -File | Sort-Object FullName)
$sha=foreach($f in $all){
 if($f.Name -match '(?i)[.]pdb$|[.]jsonl$|^openvr_api[.]dll$|^(un)?register[_-]driver|^config[.]json$|^assist[.]json$|^vrpathreg[.]exe$' -or $f.FullName -match '[\\/](backups|[.]git)[\\/]'){throw "Excluded data: $($f.Name)"}
 (Get-FileHash -LiteralPath $f.FullName).Hash.ToLowerInvariant()+' *'+$f.FullName.Substring($pkg.Length+1).Replace('\','/')
}
$sha | Set-Content -LiteralPath (Join-Path $pkg 'SHA256SUMS.txt') -Encoding ascii
$zip="$pkg.zip"
Compress-Archive -Path (Join-Path $pkg '*') -DestinationPath $zip
$unzip=Join-Path $run 'verified-extraction'
Expand-Archive -LiteralPath $zip -DestinationPath $unzip
$extracted=@(Get-ChildItem -LiteralPath $unzip -Recurse -File)
if($extracted.Count -ne $all.Count+1){throw 'Unexpected archive membership'}
foreach($l in Get-Content -LiteralPath (Join-Path $unzip 'SHA256SUMS.txt')){
 $a=$l -split ' \*',2
 if((Get-FileHash -LiteralPath (Join-Path $unzip $a[1])).Hash.ToLowerInvariant() -ne $a[0]){throw 'Archive checksum mismatch'}
}
$driverRel='owner-driver/'+$m.name+'/bin/win64/'+$libs[0].Name
$data=[pscustomobject]@{
 Zip=$zip; SHA256=(Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant(); Bytes=(Get-Item -LiteralPath $zip).Length
 Files=$extracted.Count; Extracted=$unzip
 Exe=(Join-Path $unzip 'app/RoyFingerSmootherOwner3.exe')
 ExeSHA256=(Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant()
 Driver=$(if($driverRel){Join-Path $unzip $driverRel})
 DriverSHA256=$(if($driverRel){(Get-FileHash -LiteralPath (Join-Path $unzip $driverRel)).Hash.ToLowerInvariant()})
}
$data|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $run 'owner-delivery.json') -Encoding utf8
$data|ConvertTo-Json
