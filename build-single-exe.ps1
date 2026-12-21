<#
.SYNOPSIS
    Builds, tests, and publishes VSLayout Studio v0.10.0 as a single self-contained 64-bit Windows .exe.
.DESCRIPTION
    Requires .NET 10 SDK (win-x64). Runs all xUnit concurrency & parsing tests first,
    then publishes a single-file ReadyToRun self-contained executable with SHA-256 checksum.
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$version = '0.10.0'
$outDir = Join-Path $root "dist\VSLayoutStudio-v$version-win-x64"

Write-Host '============================================================' -ForegroundColor Cyan
Write-Host "  VSLayout Studio v$version — 64-Bit Single-EXE Build" -ForegroundColor Cyan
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

Write-Host '[3/4] Publishing Single-File Self-Contained 64-Bit EXE...' -ForegroundColor Cyan
if (Test-Path $outDir) { Remove-Item -Path $outDir -Recurse -Force }

$publishArgs = @(
    'publish',
    (Join-Path $root 'src\VSLayoutStudio.UI\VSLayoutStudio.UI.csproj'),
    '-c', $Configuration,
    '-r', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:PublishReadyToRun=true',
    '-o', $outDir
)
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
Write-Host "Build Succeeded! Single EXE: $exePath ($sizeMb MB)" -ForegroundColor Green
Write-Host "SHA-256: $hash" -ForegroundColor Gray
