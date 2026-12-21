<#
.SYNOPSIS
    Builds, tests, and publishes VSLayout Studio v0.14.1 (build 20261221) for Windows x64.
.DESCRIPTION
    Default build requires the .NET 10 Desktop Runtime (x64) on the target machine (~1 MB).
    Pass -SelfContained to bundle the .NET 10 runtime for air-gapped machines (~60 MB).
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$SelfContained,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$version = '0.14.1'
$buildDate = '20261221'
$modeLabel = if ($SelfContained) { 'Self-Contained' } else { 'Framework-Dependent' }
$suffix = if ($SelfContained) { 'win-x64-selfcontained' } else { 'win-x64' }
$outDir = Join-Path $root "dist\VSLayoutStudio-v$version-$suffix"

Write-Host '============================================================' -ForegroundColor Cyan
Write-Host "  VSLayout Studio v$version — Windows x64 Build ($modeLabel)" -ForegroundColor Cyan
Write-Host '============================================================' -ForegroundColor Cyan

# Verify .NET 10 SDK
$sdkVersion = (& dotnet --version).Trim()
Write-Host "[1/4] Detected .NET SDK: $sdkVersion" -ForegroundColor Green
if (-not $sdkVersion.StartsWith('10.')) {
    Write-Warning "Expected .NET 10 SDK (LTS). Detected: $sdkVersion. Continuing..."
}

# Capture Git short SHA if available for SemVer build metadata
$gitSha = ''
try {
    $gitSha = (& git -C $root rev-parse --short HEAD 2>$null).Trim()
} catch { }

if (-not $SkipTests) {
    Write-Host '[2/4] Running Core & Concurrency xUnit Test Suite...' -ForegroundColor Cyan
    & dotnet test (Join-Path $root 'tests\VSLayoutStudio.Tests\VSLayoutStudio.Tests.csproj') -c $Configuration -p:Platform=x64 --nologo
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed with exit code $LASTEXITCODE." }
} else {
    Write-Host '[2/4] Skipping tests (-SkipTests specified).' -ForegroundColor Yellow
}

Write-Host "[3/4] Publishing Windows x64 ($modeLabel)..." -ForegroundColor Cyan
if (Test-Path $outDir) { Remove-Item -Path $outDir -Recurse -Force }

$publishArgs = @(
    'publish',
    (Join-Path $root 'src\VSLayoutStudio.UI\VSLayoutStudio.UI.csproj'),
    '-c', $Configuration,
    '-r', 'win-x64',
    '-o', $outDir
)

if ($SelfContained) {
    $publishArgs += @(
        '--self-contained', 'true',
        '-p:SelfContained=true'
    )
} else {
    $publishArgs += @(
        '--self-contained', 'false',
        '-p:SelfContained=false'
    )
}

if ($gitSha) {
    $publishArgs += "-p:SourceRevisionId=$gitSha"
}

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

$exePath = Join-Path $outDir 'VSLayoutStudio.exe'
if (-not (Test-Path $exePath)) { throw "Expected executable not found at '$exePath'." }

Write-Host '[4/4] Generating SHA-256 Checksum...' -ForegroundColor Cyan
$hash = (Get-FileHash -Path $exePath -Algorithm SHA256).Hash
$checksumFile = Join-Path $outDir 'VSLayoutStudio.exe.sha256'
"$hash  VSLayoutStudio.exe" | Set-Content -Path $checksumFile -Encoding ascii

$sizeMb = [Math]::Round((Get-Item $exePath).Length / 1MB, 2)
Write-Host ''
Write-Host "Build Succeeded: $exePath ($sizeMb MB, $modeLabel)" -ForegroundColor Green
Write-Host "SHA-256: $hash" -ForegroundColor Gray
