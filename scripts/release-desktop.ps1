#Requires -Version 5.1
<#
.SYNOPSIS
    Publishes the AwaDock desktop app as a NativeAOT single-file Windows x64
    release and prepares the downloadable release artifacts.

.DESCRIPTION
    Steps:
      1. dotnet publish src\AwaDock.Desktop\AwaDock.Desktop.csproj -c Release
           -r win-x64 --self-contained true
           -p:PublishAot=true -p:NativeAot=true -p:SizeOptimized=true
           -p:OptimizationPreference=Speed -o artifacts\win-x64
      2. Copy the published executable to artifacts\AwaDock.exe.
      3. Compute its SHA-256 and write artifacts\SHA256SUMS.txt
         (sha256sum-compatible: "<hash>  AwaDock.exe").
      4. Print artifact sizes.

    NativeAOT publishing requires the MSVC build tools (link.exe / Windows SDK)
    on the machine doing the release.

.PARAMETER SkipPublish
    Reuse the existing artifacts\win-x64 output instead of running dotnet publish.

.EXAMPLE
    pwsh -File scripts\release-desktop.ps1
    pwsh -File scripts\release-desktop.ps1 -SkipPublish
#>
[CmdletBinding()]
param(
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$Project = Join-Path $Root 'src\AwaDock.Desktop\AwaDock.Desktop.csproj'
$ArtifactsDir = Join-Path $Root 'artifacts'
$PublishDir = Join-Path $ArtifactsDir 'win-x64'
$TargetExe = Join-Path $ArtifactsDir 'AwaDock.exe'
$SumsPath = Join-Path $ArtifactsDir 'SHA256SUMS.txt'
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Format-Size {
    param([long]$Bytes)
    if ($Bytes -ge 1MB) { return ('{0:N2} MB ({1:N0} bytes)' -f ($Bytes / 1MB), $Bytes) }
    if ($Bytes -ge 1KB) { return ('{0:N1} KB ({1:N0} bytes)' -f ($Bytes / 1KB), $Bytes) }
    return ('{0:N0} bytes' -f $Bytes)
}

Write-Host '== AwaDock desktop release (NativeAOT, win-x64) ==' -ForegroundColor Cyan
Write-Host "Repo root : $Root"
Write-Host ''

# ---------------------------------------------------------------------------
# 1. Publish
# ---------------------------------------------------------------------------
if ($SkipPublish) {
    Write-Host '[1/4] Skipping dotnet publish (-SkipPublish).' -ForegroundColor Yellow
} else {
    Write-Host '[1/4] Publishing AwaDock.Desktop (Release, NativeAOT single-file)...' -ForegroundColor Cyan
    if (Test-Path -LiteralPath $PublishDir) {
        Remove-Item -LiteralPath $PublishDir -Recurse -Force
    }
    Push-Location $Root
    try {
        & dotnet publish $Project `
            -c Release `
            -r win-x64 `
            --self-contained true `
            -p:PublishAot=true `
            -p:NativeAot=true `
            -p:SizeOptimized=true `
            -p:OptimizationPreference=Speed `
            -o $PublishDir
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed with exit code $LASTEXITCODE"
        }
    } finally {
        Pop-Location
    }
}

if (-not (Test-Path -LiteralPath $PublishDir -PathType Container)) {
    throw "Publish directory not found: $PublishDir (run without -SkipPublish first)."
}

# ---------------------------------------------------------------------------
# 2. Collect the single-file executable as artifacts\AwaDock.exe
# ---------------------------------------------------------------------------
# The project file is AwaDock.Desktop.csproj, so the produced binary is named
# AwaDock.Desktop.exe unless the project sets AssemblyName to AwaDock.
$sourceExe = $null
foreach ($candidate in @('AwaDock.exe', 'AwaDock.Desktop.exe')) {
    $path = Join-Path $PublishDir $candidate
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $sourceExe = Get-Item -LiteralPath $path
        break
    }
}
if ($null -eq $sourceExe) {
    $sourceExe = Get-ChildItem -LiteralPath $PublishDir -Filter '*.exe' -File |
        Where-Object { $_.Name -notmatch '^(createdump|singlefilehost|clrcompression)' } |
        Sort-Object Length -Descending |
        Select-Object -First 1
}
if ($null -eq $sourceExe) {
    throw "No executable was found in $PublishDir."
}

[void](New-Item -ItemType Directory -Path $ArtifactsDir -Force)
Copy-Item -LiteralPath $sourceExe.FullName -Destination $TargetExe -Force
Write-Host "[2/4] Copied $($sourceExe.Name) -> artifacts\AwaDock.exe" -ForegroundColor Cyan

# ---------------------------------------------------------------------------
# 3. SHA-256 checksum file
# ---------------------------------------------------------------------------
$hash = (Get-FileHash -LiteralPath $TargetExe -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText($SumsPath, "$hash  AwaDock.exe`n", $Utf8NoBom)
Write-Host "[3/4] Wrote artifacts\SHA256SUMS.txt" -ForegroundColor Cyan

# ---------------------------------------------------------------------------
# 4. Report sizes
# ---------------------------------------------------------------------------
$exeInfo = Get-Item -LiteralPath $TargetExe
$sumsInfo = Get-Item -LiteralPath $SumsPath
$publishSize = (Get-ChildItem -LiteralPath $PublishDir -Recurse -File | Measure-Object -Property Length -Sum).Sum

Write-Host ''
Write-Host '[4/4] Release artifacts ready:' -ForegroundColor Green
Write-Host ("  artifacts\AwaDock.exe     {0}" -f (Format-Size $exeInfo.Length))
Write-Host ("  artifacts\SHA256SUMS.txt  {0}" -f (Format-Size $sumsInfo.Length))
Write-Host ("  publish folder            {0}" -f (Format-Size ([long]$publishSize)))
Write-Host ''
Write-Host ("SHA256    : {0}" -f $hash)
Write-Host ("Checksum  : {0}" -f $SumsPath)
Write-Host ("Executable: {0}" -f $TargetExe)
Write-Host ''
Write-Host 'Attach artifacts\AwaDock.exe and artifacts\SHA256SUMS.txt to the GitHub release.'

