<#
.SYNOPSIS
  Provisions the .NET SDK into bin\$Configuration\dotnet\.

.DESCRIPTION
  The SDK version is read from eng\Versions.props (single source of truth
  kept up to date by darc when Microsoft.NET.Sdk flows from dotnet/dotnet),
  so global.json does not need a 'tools.dotnet' pin.
#>
[CmdletBinding(PositionalBinding=$false)]
param(
  [string][Alias('c')] $configuration = $(if ($env:CONFIGURATION) { $env:CONFIGURATION } else { 'Debug' })
)

$ErrorActionPreference = 'Stop'

$scriptroot = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptroot '..')).Path

$versionsProps = Join-Path $repoRoot 'eng\Versions.props'
[xml] $versionsXml = Get-Content -LiteralPath $versionsProps
$sdkNode = $versionsXml.SelectSingleNode('//MicrosoftNETSdkPackageVersion')
if ($null -eq $sdkNode -or [string]::IsNullOrWhiteSpace($sdkNode.InnerText)) {
  Write-Error "Could not read <MicrosoftNETSdkPackageVersion> from $versionsProps"
  exit 1
}
$sdkVersion = $sdkNode.InnerText

$installDir = Join-Path $repoRoot "bin\$configuration\dotnet"
New-Item -ItemType Directory -Force -Path $installDir | Out-Null

# Download Microsoft's official dotnet-install.ps1 (cached under $installDir
# to avoid hitting the CDN on idempotent re-runs). Download to a temp file
# and atomically rename into place so a failed/interrupted download cannot
# poison the cache.
$installScript = Join-Path $installDir 'dotnet-install.ps1'
if (-not (Test-Path $installScript)) {
  [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
  $installScriptTmp = "$installScript.tmp.$PID"
  try {
    Invoke-WebRequest -Uri 'https://builds.dotnet.microsoft.com/dotnet/scripts/v1/dotnet-install.ps1' -OutFile $installScriptTmp -UseBasicParsing
    Move-Item -LiteralPath $installScriptTmp -Destination $installScript
  } finally {
    if (Test-Path $installScriptTmp) {
      Remove-Item -LiteralPath $installScriptTmp -Force
    }
  }
}

Write-Host "Installing .NET SDK $sdkVersion into $installDir"
& $installScript -Version $sdkVersion -InstallDir $installDir -NoPath
if ($LASTEXITCODE -ne 0) {
  exit $LASTEXITCODE
}

# Patch the private .NET SDK before any MSBuild server/worker node caches the unpatched targets.
$sdkTargetsDir = Join-Path $installDir "sdk\$sdkVersion\Sdks\Microsoft.NET.Sdk\targets"
$platformTargetsSrc = Join-Path $repoRoot 'eng\dotnet-sdk\Microsoft.NET.Sdk.PlatformPackages.targets'
$platformPatch = Join-Path $repoRoot 'eng\dotnet-sdk\Microsoft.NET.Sdk.PlatformPackages.patch'
$tfiPath = Join-Path $sdkTargetsDir 'Microsoft.NET.TargetFrameworkInference.targets'
if (-not (Test-Path -LiteralPath $tfiPath)) {
  Write-Error "Could not locate Microsoft.NET.Sdk targets in '$sdkTargetsDir'"
  exit 1
}
Copy-Item -LiteralPath $platformTargetsSrc -Destination (Join-Path $sdkTargetsDir 'Microsoft.NET.Sdk.PlatformPackages.targets') -Force
$prevCeiling = $env:GIT_CEILING_DIRECTORIES
try {
  $env:GIT_CEILING_DIRECTORIES = $installDir
  Push-Location -LiteralPath $sdkTargetsDir
  try {
    git apply --ignore-whitespace --reverse --check $platformPatch 2>$null
    if ($LASTEXITCODE -ne 0) {
      git apply --ignore-whitespace $platformPatch
      if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
      }
    }
  } finally {
    Pop-Location
  }
} finally {
  $env:GIT_CEILING_DIRECTORIES = $prevCeiling
}
if (-not (Get-Content -LiteralPath $tfiPath -Raw).Contains('Microsoft.NET.Sdk.PlatformPackages.targets')) {
  Write-Error "Failed to patch '$tfiPath'"
  exit 1
}
