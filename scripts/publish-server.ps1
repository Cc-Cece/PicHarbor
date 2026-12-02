<#
.SYNOPSIS
    Publishes self-contained single-file PicHarbor.Server binaries for all target RIDs
    into artifacts/release and emits artifacts/release/manifest.json with file sizes and SHA-256 hashes.
#>
[CmdletBinding()]
param(
    [string[]]$Rids = @("win-x64", "osx-arm64", "osx-x64", "linux-x64"),
    [string]$OutputRoot = "artifacts/release",
    [string]$LoginHelperDir = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src/PicHarbor.Server/PicHarbor.Server.csproj"
$webView2HostProject = Join-Path $repoRoot "src/PicHarbor.WebView2LoginHost/PicHarbor.WebView2LoginHost.csproj"
$fetchNativeScript = Join-Path $repoRoot "tools/fetch_native_deps.py"
$fetchPythonScript = Join-Path $repoRoot "tools/fetch_python_runtime.py"
$releaseRoot = Join-Path $repoRoot $OutputRoot
New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null

$pythonCmd = if (Get-Command python3 -ErrorAction SilentlyContinue) { "python3" } elseif (Get-Command python -ErrorAction SilentlyContinue) { "python" } else { $null }
if (-not $pythonCmd) {
    throw "Python 3 is required to fetch pinned native dependencies and standalone Python runtimes."
}

$entries = @()

foreach ($rid in $Rids) {
    $ridDir = Join-Path $releaseRoot $rid

    # 1. Fetch & SHA-256 verify pinned native media libraries (libheif, libde265, ffmpeg) — fail loudly on error.
    Write-Host "Provisioning native dependencies for $rid ..."
    & $pythonCmd $fetchNativeScript --rid $rid --output (Join-Path $repoRoot "native")
    if ($LASTEXITCODE -ne 0) {
        throw "fetch_native_deps.py failed for RID '$rid' with exit code $LASTEXITCODE."
    }

    # 2. For macOS/Linux, fetch & SHA-256 verify pinned standalone Python runtime so Google Photos sync works out of the box.
    if (-not $rid.StartsWith("win-")) {
        Write-Host "Provisioning standalone Python runtime for $rid ..."
        & $pythonCmd $fetchPythonScript --rid $rid --manifest (Join-Path $repoRoot "python-runtime.manifest.json") --output (Join-Path $repoRoot "runtimes")
        if ($LASTEXITCODE -ne 0) {
            throw "fetch_python_runtime.py failed for RID '$rid' with exit code $LASTEXITCODE."
        }
    }

    Write-Host "Publishing PicHarbor.Server for $rid -> $ridDir"
    dotnet publish $projectPath -p:PublishProfile=$rid -p:PublishDir="$ridDir/" -p:SkipNativeDepsCopy=true -p:SkipWebView2LoginHost=true
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for RID '$rid' with exit code $LASTEXITCODE."
    }

    # 3. Copy verified native media libraries into <ridDir>/native/<rid>/
    $nativeSrc = Join-Path $repoRoot "native/$rid"
    if (-not (Test-Path (Join-Path $nativeSrc ".native_deps_verified.json"))) {
        throw "Verified native dependencies missing at $nativeSrc"
    }
    $nativeDst = Join-Path $ridDir "native/$rid"
    New-Item -ItemType Directory -Force -Path $nativeDst | Out-Null
    Copy-Item -Path (Join-Path $nativeSrc "*") -Destination $nativeDst -Recurse -Force

    # 4. Bundle Windows-only WebView2 login host for win-* RIDs
    if ($rid.StartsWith("win-") -and (Test-Path $webView2HostProject)) {
        $wv2Dir = Join-Path $ridDir "webview2-host"
        Write-Host "Publishing PicHarbor.WebView2LoginHost for $rid -> $wv2Dir"
        dotnet publish $webView2HostProject -c Release -r $rid --self-contained true -o $wv2Dir
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed for PicHarbor.WebView2LoginHost ($rid) with exit code $LASTEXITCODE."
        }
    }

    # 5. Bundle verified standalone Python runtime for non-Windows RIDs
    if (-not $rid.StartsWith("win-")) {
        $pySrc = Join-Path $repoRoot "runtimes/$rid"
        if (-not (Test-Path (Join-Path $pySrc "python/bin/python3"))) {
            throw "Verified Python runtime missing at $pySrc"
        }
        $pyDst = Join-Path $ridDir "runtimes/$rid"
        New-Item -ItemType Directory -Force -Path $pyDst | Out-Null
        Copy-Item -Path (Join-Path $pySrc "*") -Destination $pyDst -Recurse -Force
    }

    # 6. Bundle headless login-helper binaries (Windows/macOS/Linux) when available
    $helperDst = Join-Path $ridDir "login-helper"
    $helperCandidates = @(
        (Join-Path $repoRoot "tools/login-helper/windows/dist/picharbor-login-helper.exe"),
        (Join-Path $repoRoot "tools/login-helper/macos/dist/PicHarborLoginHelper-macos.zip"),
        (Join-Path $repoRoot "tools/login-helper/linux/dist/picharbor-login-helper")
    )
    if ($LoginHelperDir -and (Test-Path $LoginHelperDir)) {
        $helperCandidates += @(
            (Join-Path $LoginHelperDir "picharbor-login-helper.exe"),
            (Join-Path $LoginHelperDir "PicHarborLoginHelper-macos.zip"),
            (Join-Path $LoginHelperDir "picharbor-login-helper")
        )
    }
    foreach ($helperFile in $helperCandidates) {
        if (Test-Path $helperFile) {
            New-Item -ItemType Directory -Force -Path $helperDst | Out-Null
            Copy-Item -Path $helperFile -Destination (Join-Path $helperDst (Split-Path -Leaf $helperFile)) -Force
        }
    }

    $noticesPath = Join-Path $repoRoot "THIRD_PARTY_NOTICES.md"
    if (Test-Path $noticesPath) {
        Copy-Item -Path $noticesPath -Destination (Join-Path $ridDir "THIRD_PARTY_NOTICES.md") -Force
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
