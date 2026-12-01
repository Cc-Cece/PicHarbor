<#
.SYNOPSIS
    Publishes self-contained single-file PicHarbor.Server binaries for all target RIDs
    into artifacts/release and emits artifacts/release/manifest.json with file sizes and SHA-256 hashes.
#>
[CmdletBinding()]
param(
    [string[]]$Rids = @("win-x64", "osx-arm64", "osx-x64", "linux-x64"),
    [string]$OutputRoot = "artifacts/release"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src/PicHarbor.Server/PicHarbor.Server.csproj"
$releaseRoot = Join-Path $repoRoot $OutputRoot
New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null

$entries = @()

foreach ($rid in $Rids) {
    $ridDir = Join-Path $releaseRoot $rid
    Write-Host "Publishing PicHarbor.Server for $rid -> $ridDir"
    dotnet publish $projectPath -p:PublishProfile=$rid -p:PublishDir="$ridDir/"
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for RID '$rid' with exit code $LASTEXITCODE."
    }

    $exeName = if ($rid.StartsWith("win-")) { "PicHarbor.Server.exe" } else { "PicHarbor.Server" }
    $binaryPath = Join-Path $ridDir $exeName
    if (-not (Test-Path $binaryPath)) {
        throw "Expected published binary not found: $binaryPath"
    }

    $info = Get-Item $binaryPath
    $sha256 = (Get-FileHash -Path $binaryPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $entries += [ordered]@{
        rid      = $rid
        fileName = "$rid/$exeName"
        sizeBytes = $info.Length
        sha256   = $sha256
    }
}

$manifest = [ordered]@{
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
    artifacts      = $entries
}

$manifestPath = Join-Path $releaseRoot "manifest.json"
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath -Encoding utf8
Write-Host "Wrote release manifest: $manifestPath"
