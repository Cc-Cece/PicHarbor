<#
.SYNOPSIS
    Publishes true single-file self-contained PicHarbor.Server binaries for all 5 target RIDs
    (win-x64, linux-x64, linux-arm64, osx-x64, osx-arm64). All companion components
    (native libheif/libde265/ffmpeg, mac/linux Python runtime, Windows WebView2 host + Vault service,
    and 3-platform login helpers) are embedded inside the single executable and extracted on first run
    into <DataDir>/runtime-cache/ with SHA-256 marker reuse.
#>
[CmdletBinding()]
param(
    [string[]]$Rids = @("win-x64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"),
    [string]$OutputRoot = "artifacts/release",
    [string]$LoginHelperDir = "",
    [switch]$DebugSidecar
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-ZipFromDirectory {
    param([string]$SourceDir, [string]$ZipPath)
    if (Test-Path $ZipPath) { Remove-Item -Force $ZipPath }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($SourceDir, $ZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src/PicHarbor.Server/PicHarbor.Server.csproj"
$webView2HostProject = Join-Path $repoRoot "src/PicHarbor.WebView2LoginHost/PicHarbor.WebView2LoginHost.csproj"
$vaultProject = Join-Path $repoRoot "src/PicHarbor.Vault/PicHarbor.Vault.csproj"
$fetchNativeScript = Join-Path $repoRoot "tools/fetch_native_deps.py"
$fetchPythonScript = Join-Path $repoRoot "tools/fetch_python_runtime.py"
$releaseRoot = Join-Path $repoRoot $OutputRoot
New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null

$pythonCmd = $null
foreach ($candidate in @("python", "python3")) {
    if (Get-Command $candidate -ErrorAction SilentlyContinue) {
        & $candidate --version *> $null
        if ($LASTEXITCODE -eq 0) {
            $pythonCmd = $candidate
            break
        }
    }
}
if (-not $pythonCmd) {
    throw "Python 3 is required to fetch pinned native dependencies and standalone Python runtimes."
}

$entries = @()

foreach ($rid in $Rids) {
    $ridDir = Join-Path $releaseRoot $rid
    if (Test-Path $ridDir) { Remove-Item -Recurse -Force $ridDir }
    New-Item -ItemType Directory -Force -Path $ridDir | Out-Null

    $stageRoot = Join-Path $repoRoot "artifacts/bundle-stage/$rid"
    if (Test-Path $stageRoot) { Remove-Item -Recurse -Force $stageRoot }
    $bundleDir = Join-Path $stageRoot "zips"
    New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null

    # 1. Fetch & SHA-256 verify pinned native media libraries (libheif, libde265, ffmpeg full)
    Write-Host "Provisioning native dependencies for $rid ..."
    & $pythonCmd $fetchNativeScript --rid $rid --output (Join-Path $repoRoot "native")
    if ($LASTEXITCODE -ne 0) {
        throw "fetch_native_deps.py failed for RID '$rid' with exit code $LASTEXITCODE."
    }
    $nativeSrc = Join-Path $repoRoot "native/$rid"
    if (-not (Test-Path (Join-Path $nativeSrc ".native_deps_verified.json"))) {
        throw "Verified native dependencies missing at $nativeSrc"
    }
    New-ZipFromDirectory -SourceDir $nativeSrc -ZipPath (Join-Path $bundleDir "bundle-native.zip")

    # 2. Windows: publish WebView2 login host + Vault service executable and pack into embedded bundles
    if ($rid.StartsWith("win-")) {
        if (Test-Path $webView2HostProject) {
            $wv2Stage = Join-Path $stageRoot "webview2-host"
            Write-Host "Publishing PicHarbor.WebView2LoginHost for $rid ..."
            dotnet publish $webView2HostProject -c Release -r $rid --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $wv2Stage
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet publish failed for PicHarbor.WebView2LoginHost ($rid) with exit code $LASTEXITCODE."
            }
            New-ZipFromDirectory -SourceDir $wv2Stage -ZipPath (Join-Path $bundleDir "bundle-webview2-host.zip")
        }

        if (Test-Path $vaultProject) {
            $vaultStage = Join-Path $stageRoot "vault-service"
            Write-Host "Publishing PicHarbor.Vault for $rid ..."
            dotnet publish $vaultProject -c Release -r $rid --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o $vaultStage
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet publish failed for PicHarbor.Vault ($rid) with exit code $LASTEXITCODE."
            }
            New-ZipFromDirectory -SourceDir $vaultStage -ZipPath (Join-Path $bundleDir "bundle-vault.zip")
        }
    }

    # 3. macOS / Linux: fetch & verify standalone Python runtime and pack into embedded bundle
    if (-not $rid.StartsWith("win-")) {
        Write-Host "Provisioning standalone Python runtime for $rid ..."
        & $pythonCmd $fetchPythonScript --rid $rid --manifest (Join-Path $repoRoot "python-runtime.manifest.json") --output (Join-Path $repoRoot "runtimes")
        if ($LASTEXITCODE -ne 0) {
            throw "fetch_python_runtime.py failed for RID '$rid' with exit code $LASTEXITCODE."
        }
        $pySrc = Join-Path $repoRoot "runtimes/$rid"
        if (-not (Test-Path (Join-Path $pySrc "python/bin/python3"))) {
            throw "Verified Python runtime missing at $pySrc"
        }
        New-ZipFromDirectory -SourceDir $pySrc -ZipPath (Join-Path $bundleDir "bundle-python.zip")
    }

    # 4. Pack 3-platform headless login helpers if present
    $helperStage = Join-Path $stageRoot "login-helper"
    $helperNames = @(
        "picharbor-login-helper.exe",
        "PicHarborLoginHelper-macos.dmg",
        "picharbor-login-helper"
    )
    if ($LoginHelperDir) {
        # Release publishes pass -LoginHelperDir: every helper must be there.
        # A silently missing helper (alpha5 shipped without the macOS zip)
        # turns the in-app download into a dead GitHub fallback link.
        if (-not (Test-Path $LoginHelperDir)) {
            throw "LoginHelperDir not found: $LoginHelperDir"
        }
        $missingHelpers = @($helperNames | Where-Object { -not (Test-Path (Join-Path $LoginHelperDir $_)) })
        if ($missingHelpers.Count -gt 0) {
            throw "Login helpers missing from ${LoginHelperDir}: $($missingHelpers -join ', ')"
        }
    }
    $helperCandidates = @(
        (Join-Path $repoRoot "tools/login-helper/windows/dist/picharbor-login-helper.exe"),
        (Join-Path $repoRoot "tools/login-helper/macos/dist/PicHarborLoginHelper-macos.dmg"),
        (Join-Path $repoRoot "tools/login-helper/linux/dist/picharbor-login-helper")
    )
    if ($LoginHelperDir) {
        $helperCandidates += @(
            (Join-Path $LoginHelperDir "picharbor-login-helper.exe"),
            (Join-Path $LoginHelperDir "PicHarborLoginHelper-macos.dmg"),
            (Join-Path $LoginHelperDir "picharbor-login-helper")
        )
    }
    $foundHelper = $false
    foreach ($helperFile in $helperCandidates) {
        if (Test-Path $helperFile) {
            New-Item -ItemType Directory -Force -Path $helperStage | Out-Null
            Copy-Item -Path $helperFile -Destination (Join-Path $helperStage (Split-Path -Leaf $helperFile)) -Force
            $foundHelper = $true
        }
    }
    if ($LoginHelperDir) {
        $stagedHelpers = @(Get-ChildItem -Path $helperStage -File | Select-Object -ExpandProperty Name)
        $missingStaged = @($helperNames | Where-Object { $_ -notin $stagedHelpers })
        if ($missingStaged.Count -gt 0) {
            throw "Login helpers missing from bundle stage: $($missingStaged -join ', ')"
        }
    }
    if ($foundHelper) {
        New-ZipFromDirectory -SourceDir $helperStage -ZipPath (Join-Path $bundleDir "bundle-login-helper.zip")
    }

    # 5. Pack Web UI static assets (wwwroot + Gui WebAssets/gallery) into embedded bundle
    $wwwrootSrc = Join-Path $repoRoot "src/PicHarbor.Server/wwwroot"
    $galleryAssetsSrc = Join-Path $repoRoot "src/PicHarbor.Gui/WebAssets/gallery"
    if (-not (Test-Path (Join-Path $wwwrootSrc "index.html"))) {
        throw "Web UI wwwroot missing at $wwwrootSrc"
    }
    $wwwrootStage = Join-Path $stageRoot "wwwroot"
    New-Item -ItemType Directory -Force -Path $wwwrootStage | Out-Null
    Copy-Item -Path (Join-Path $wwwrootSrc "*") -Destination $wwwrootStage -Recurse -Force
    if (Test-Path $galleryAssetsSrc) {
        $galleryDst = Join-Path $wwwrootStage "gallery-assets"
        New-Item -ItemType Directory -Force -Path $galleryDst | Out-Null
        Copy-Item -Path (Join-Path $galleryAssetsSrc "*") -Destination $galleryDst -Recurse -Force
    }
    New-ZipFromDirectory -SourceDir $wwwrootStage -ZipPath (Join-Path $bundleDir "bundle-wwwroot.zip")

    # 6. Publish true single-file PicHarbor.Server with all bundles embedded
    Write-Host "Publishing true single-file PicHarbor.Server for $rid -> $ridDir"
    $publishOutBase = Join-Path $stageRoot "bin\"
    dotnet publish $projectPath `
        -p:PublishProfile=$rid `
        -p:PublishDir="$ridDir/" `
        -p:BaseOutputPath="$publishOutBase" `
        -p:BundleStageDir="$bundleDir" `
        -p:SkipNativeDepsCopy=true `
        -p:SkipWebView2LoginHost=true
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for RID '$rid' with exit code $LASTEXITCODE."
    }

    $exeName = if ($rid.StartsWith("win-")) { "PicHarbor.Server.exe" } else { "PicHarbor.Server" }
    $binaryPath = Join-Path $ridDir $exeName
    if (-not (Test-Path $binaryPath)) {
        throw "Expected published binary not found: $binaryPath"
    }

    # Keep output strictly single-file unless -DebugSidecar is explicitly requested.
    if (-not $DebugSidecar) {
        Get-ChildItem -Path $ridDir | Where-Object { $_.Name -ne $exeName } | Remove-Item -Recurse -Force
    } else {
        $nativeDst = Join-Path $ridDir "native/$rid"
        New-Item -ItemType Directory -Force -Path $nativeDst | Out-Null
        Copy-Item -Path (Join-Path $nativeSrc "*") -Destination $nativeDst -Recurse -Force
    }

    $info = Get-Item $binaryPath
    $sha256 = (Get-FileHash -Path $binaryPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sha256  $exeName" | Set-Content -Path "$binaryPath.sha256" -Encoding ascii
    $entries += [ordered]@{
        rid       = $rid
        fileName  = "$rid/$exeName"
        sizeBytes = $info.Length
        sha256    = $sha256
    }
}

$manifest = [ordered]@{
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
    singleFile     = (-not $DebugSidecar)
    artifacts      = $entries
}

$manifestPath = Join-Path $releaseRoot "manifest.json"
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath -Encoding utf8
Write-Host "Wrote release manifest: $manifestPath"
