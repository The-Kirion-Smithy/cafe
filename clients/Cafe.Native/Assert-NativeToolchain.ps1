[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('maui-windows','maui-android')][string]$Workload)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
  $pin=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'global.json') | ConvertFrom-Json
  $sdk=(dotnet --version).Trim()
  if($LASTEXITCODE -ne 0 -or $sdk -cne $pin.sdk.version){throw "Unexpected selected SDK: $sdk"}
  $set=(dotnet workload --version).Trim()
  if($LASTEXITCODE -ne 0 -or $set -cne $pin.sdk.workloadVersion){throw "Unexpected workload set: $set"}
  $list=dotnet workload list
  if($LASTEXITCODE -ne 0){throw 'Workload listing failed.'}
  if(!($list -match ("^\s*"+[regex]::Escape($Workload)+"\s+10\."))){throw "Missing compatible pinned workload: $Workload"}
  "Selected SDK: $sdk";"Selected workload set: $set";$list
} finally { Pop-Location }
