# Non-production package preparation only. Does not install, deploy or publish a release.
[CmdletBinding()]
param(
  [Parameter(Mandatory)][ValidateSet('Windows','Android')][string]$Platform,
  [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$BuildNumber,
  [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedHead,
  [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$project=Join-Path $PSScriptRoot 'Cafe.Native.csproj'
$head=(git -C $PSScriptRoot rev-parse HEAD).Trim()
if($LASTEXITCODE -ne 0 -or $head -cne $ExpectedHead){throw 'Exact source SHA mismatch.'}
$dirty=git -C $PSScriptRoot status --porcelain
if($LASTEXITCODE -ne 0 -or $dirty){throw 'Package only a clean checkout.'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $out){throw 'Use a new output directory; existing packages are never overwritten.'}
if($Platform -eq 'Windows' -and -not $IsWindows){throw 'Windows publish requires Windows.'}
if($Platform -eq 'Android'){
  foreach($name in @('CAFE_STAGE_KEYSTORE','CAFE_STAGE_KEY_ALIAS','CAFE_STAGE_KEY_PASS','CAFE_STAGE_STORE_PASS','CAFE_STAGE_APKSIGNER','CAFE_STAGE_CERT_SHA256')){
    if([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))){throw "Missing approved staging input: $name"}
  }
  if(!(Test-Path -LiteralPath $env:CAFE_STAGE_KEYSTORE -PathType Leaf) -or !(Test-Path -LiteralPath $env:CAFE_STAGE_APKSIGNER -PathType Leaf)){throw 'Approved signing tool or keystore unavailable.'}
  if($env:CAFE_STAGE_CERT_SHA256 -notmatch '^[a-fA-F0-9]{64}$'){throw 'Expected signing certificate SHA-256 is invalid.'}
}
$workload=if($Platform -eq 'Windows'){'maui-windows'}else{'maui-android'}
& (Join-Path $PSScriptRoot 'Assert-NativeToolchain.ps1') -Workload $workload
New-Item -ItemType Directory -Path $out | Out-Null
$publish=Join-Path $out 'publish'
$tfm=if($Platform -eq 'Windows'){'net10.0-windows10.0.19041.0'}else{'net10.0-android'}
$arguments=@('publish',$project,'-c','Release','-f',$tfm,"-p:TargetFrameworks=$tfm","-p:ApplicationDisplayVersion=$Version","-p:ApplicationVersion=$BuildNumber","-p:PublishDir=$publish",'-p:NuGetAudit=true','-p:NuGetAuditMode=all')
if($Platform -eq 'Windows'){
  $arguments+=@('-p:RuntimeIdentifierOverride=win-x64','-p:WindowsPackageType=None','-p:WindowsAppSDKSelfContained=true','-p:SelfContained=true')
}else{
  $arguments+=@('-p:AndroidPackageFormats=apk','-p:AndroidKeyStore=true',"-p:AndroidSigningKeyStore=$env:CAFE_STAGE_KEYSTORE","-p:AndroidSigningKeyAlias=$env:CAFE_STAGE_KEY_ALIAS",'-p:AndroidSigningKeyPass=env:CAFE_STAGE_KEY_PASS','-p:AndroidSigningStorePass=env:CAFE_STAGE_STORE_PASS')
}
Push-Location $PSScriptRoot
try { & dotnet @arguments; if($LASTEXITCODE -ne 0){throw 'Native publish failed.'} } finally { Pop-Location }
$basename="cafe-stage-$Platform-$Version-$BuildNumber-$($head.Substring(0,12))"
if($Platform -eq 'Windows'){
  if(!(Test-Path -LiteralPath (Join-Path $publish 'Cafe.Native.exe') -PathType Leaf)){throw 'Expected Windows executable unavailable.'}
  $package=Join-Path $out "$basename-portable.zip"
  Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $package
  $kind='Windows portable archive; not MSIX, not signed installer'
}else{
  $apks=@(Get-ChildItem -LiteralPath $publish -File -Filter '*-Signed.apk')
  if($apks.Count -ne 1){throw 'Expected exactly one signed APK.'}
  $verification=& $env:CAFE_STAGE_APKSIGNER verify --print-certs $apks[0].FullName
  if($LASTEXITCODE -ne 0){throw 'APK signature verification failed.'}
  $certs=@($verification | Select-String '^Signer #\d+ certificate SHA-256 digest: ([a-fA-F0-9]{64})$')
  if($certs.Count -ne 1 -or $certs[0].Matches[0].Groups[1].Value -ine $env:CAFE_STAGE_CERT_SHA256){throw 'APK signer does not match approved staging certificate.'}
  $package=Join-Path $out "$basename.apk"
  Copy-Item -LiteralPath $apks[0].FullName -Destination $package
  $kind='Android staging-signed APK; installation not verified'
}
$hash=(Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
[ordered]@{sourceSha=$head;sdk='10.0.404';workloadSet='10.0.404';platform=$Platform;version=$Version;buildNumber=$BuildNumber;package=[IO.Path]::GetFileName($package);sha256=$hash;classification=$kind;installationVerified=$false;operationalAcceptance=$false} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'package-evidence.json')
