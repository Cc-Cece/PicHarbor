param(
    [string]$WebView2Version = "1.0.4258.31",
    [string]$Arch = "x64",
    [string]$Proxy = "",
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"

# Default proxy to HTTPS_PROXY / https_proxy when -Proxy is not explicitly supplied.
if (-not $PSBoundParameters.ContainsKey("Proxy")) {
    if (-not [string]::IsNullOrWhiteSpace($env:HTTPS_PROXY)) {
        $Proxy = $env:HTTPS_PROXY
    } elseif (-not [string]::IsNullOrWhiteSpace($env:https_proxy)) {
        $Proxy = $env:https_proxy
    }
}

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $ScriptDir "dist"
}
$BuildDir = Join-Path $ScriptDir "build"
$CacheDir = Join-Path $ScriptDir ".cache\webview2-$WebView2Version"

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path $BuildDir | Out-Null

# 1. Resolve WebView2 native SDK (prefer local NuGet cache, otherwise download via NuGet API)
$NuGetCached = Join-Path $env:USERPROFILE ".nuget\packages\microsoft.web.webview2\$WebView2Version"
$SdkRoot = $null
if (Test-Path (Join-Path $NuGetCached "build\native\include\WebView2.h")) {
    $SdkRoot = $NuGetCached
} elseif (Test-Path (Join-Path $CacheDir "build\native\include\WebView2.h")) {
    $SdkRoot = $CacheDir
} else {
    Write-Host "Downloading Microsoft.Web.WebView2 $WebView2Version from NuGet..."
    New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
    $nupkgPath = Join-Path $CacheDir "webview2.nupkg"
    $url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$WebView2Version/microsoft.web.webview2.$WebView2Version.nupkg"
    $invokeParams = @{ Uri = $url; OutFile = $nupkgPath }
    if (-not [string]::IsNullOrWhiteSpace($Proxy)) {
        $invokeParams["Proxy"] = $Proxy
    }
    $maxAttempts = 3
    for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
        try {
            Invoke-WebRequest @invokeParams
            break
        } catch {
            if ($attempt -ge $maxAttempts) {
                throw
            }
            $delaySec = $attempt * 3
            Write-Warning "WebView2 NuGet download attempt $attempt/$maxAttempts failed: $($_.Exception.Message). Retrying in ${delaySec}s..."
            Start-Sleep -Seconds $delaySec
        }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($nupkgPath, $CacheDir, $true)
    Remove-Item -Force $nupkgPath
    $SdkRoot = $CacheDir
}

$WebView2Include = Join-Path $SdkRoot "build\native\include"
$WebView2Lib = Join-Path $SdkRoot "build\native\$Arch\WebView2LoaderStatic.lib"
if (-not (Test-Path (Join-Path $WebView2Include "WebView2.h")) -or -not (Test-Path $WebView2Lib)) {
    throw "WebView2 native SDK files not found under $SdkRoot"
}

# 2. Locate MSVC toolchain via vswhere
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found. Please install Visual Studio Build Tools with C++ workload."
}
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ([string]::IsNullOrWhiteSpace($vsPath)) {
    throw "MSVC C++ toolchain not found."
}
$vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
if ($Arch -eq "arm64") {
    $vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvarsamd64_arm64.bat"
}
if (-not (Test-Path $vcvars)) {
    throw "vcvars script not found: $vcvars"
}

$srcFile = Join-Path $ScriptDir "main.cpp"
$objFile = Join-Path $BuildDir "main.obj"
$exeFile = Join-Path $OutDir "picharbor-login-helper.exe"

Write-Host "Building $exeFile ($Arch, WebView2 $WebView2Version)..."

# Run cl.exe inside vcvars environment
$clCmd = "`"$vcvars`" && cl /nologo /utf-8 /std:c++20 /O1 /Os /MT /EHsc /GL /Gy /GF /GR- /DNDEBUG /W4 /WX- " +
         "/I`"$WebView2Include`" /Fo`"$objFile`" `"$srcFile`" " +
         "/link /NOLOGO /LTCG /OPT:REF /OPT:ICF /SUBSYSTEM:WINDOWS /INCREMENTAL:NO /DEBUG:NONE " +
         "`"$WebView2Lib`" /OUT:`"$exeFile`""

cmd.exe /c $clCmd
if ($LASTEXITCODE -ne 0) {
    throw "MSVC compilation failed with exit code $LASTEXITCODE"
}

$item = Get-Item $exeFile
Write-Host ("Built: {0} ({1:N0} bytes / {2:N1} KB)" -f $item.FullName, $item.Length, ($item.Length / 1KB))
