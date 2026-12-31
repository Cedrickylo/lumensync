#Requires -Version 5.1
<#
.SYNOPSIS
    Builds a compact, trimmed Release staging bundle for LumenSync (WinUI 3 App + Host)
    and compiles the standard Windows 11 dark-mode Inno Setup installer(s).
.PARAMETER Version
    Optional semantic version override for the build and installer (e.g. "1.2.0" or "1.2.0-rc.1").
    Leading "v" is stripped. When omitted, reads <Version> directly from Directory.Build.props.
.PARAMETER SkipSmokeTest
    Skips launching the staged WinUI 3 executable (intended for headless CI runners without
    Windows App Runtime or an interactive desktop session). Still validates staged payload integrity.
.PARAMETER CreatePortableZip
    Also creates a compact portable archive at dist\LumenSync-Portable-<Version>-x64.zip.
.PARAMETER BuildOfflineInstaller
    Also downloads/verifies official Microsoft redistributables (.NET 11 Desktop Runtime x64 &
    Windows App Runtime 1.8 x64) and compiles the offline all-in-one installer at
    dist\LumenSync-Setup-Offline-<Version>-x64.exe.
.PARAMETER PrereqCacheDir
    Optional directory to cache downloaded Microsoft redistributable installers across builds.
    Defaults to dist\prereqs.
.PARAMETER IsccPath
    Optional explicit path to Inno Setup's ISCC.exe compiler.
#>
param(
    [string]$Version = "",
    [switch]$SkipSmokeTest,
    [switch]$CreatePortableZip,
    [switch]$BuildOfflineInstaller,
    [string]$PrereqCacheDir = "",
    [string]$IsccPath = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot "Directory.Build.props"

if ([string]::IsNullOrWhiteSpace($Version)) {
    if (-not (Test-Path $propsPath)) {
        throw "Version was not specified and Directory.Build.props was not found at '$propsPath'."
    }
    [xml]$propsXml = Get-Content -Path $propsPath -Raw
    $Version = ($propsXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not resolve <Version> from '$propsPath'. Set <Version> in Directory.Build.props or pass -Version."
    }
    $Version = $Version.Trim()
}

$cleanVersion = $Version.Trim().TrimStart('v', 'V')
if ($cleanVersion -notmatch '^(\d+\.\d+\.\d+)(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$') {
    throw "Invalid semantic version '$Version'. Expected format like '1.0.0' or '1.2.0-rc.1'."
}
$fourPartVersion = "$($Matches[1]).0"

$distDir = Join-Path $repoRoot "dist"
$stagingRoot = Join-Path $distDir "staging"
$trimTmp = Join-Path $distDir "trim-tmp"
$appStage = Join-Path $stagingRoot "app"
$appProj = Join-Path $repoRoot "src\LumenSync.App\LumenSync.App.csproj"
$hostProj = Join-Path $repoRoot "src\LumenSync.Host\LumenSync.Host.csproj"

$versionProps = @(
    "-p:Version=$cleanVersion",
    "-p:FileVersion=$fourPartVersion",
    "-p:AssemblyVersion=$fourPartVersion"
)

function Assert-MicrosoftSignedBinary {
    param([Parameter(Mandatory)][string]$FilePath)

    $sig = Get-AuthenticodeSignature -FilePath $FilePath
    if ($sig.Status -ne 'Valid') {
        throw "Authenticode signature check failed for '$FilePath' (Status=$($sig.Status), Message=$($sig.StatusMessage))."
    }
    $subject = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { '' }
    if ($subject -notmatch 'O=Microsoft Corporation') {
        throw "Unexpected signer certificate for '$FilePath': '$subject'. Expected Microsoft Corporation."
    }
}

function Download-FileWithRetry {
    param(
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$DestinationPath
    )

    $partPath = "$DestinationPath.part"
    if (Test-Path $partPath) { Remove-Item $partPath -Force }

    $prevProgress = $ProgressPreference
    $ProgressPreference = 'SilentlyContinue'
    try {
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            try {
                Invoke-WebRequest -Uri $Url -OutFile $partPath -UseBasicParsing -MaximumRedirection 10
                Move-Item -Path $partPath -Destination $DestinationPath -Force
                return
            }
            catch {
                if (Test-Path $partPath) { Remove-Item $partPath -Force -ErrorAction SilentlyContinue }
                if ($attempt -ge 3) { throw }
                Write-Host "    Download attempt $attempt failed ($($_.Exception.Message)); retrying..." -ForegroundColor Yellow
                Start-Sleep -Seconds (2 * $attempt)
            }
        }
    }
    finally {
        $ProgressPreference = $prevProgress
    }
}

function Ensure-OfflinePrerequisites {
    param([Parameter(Mandatory)][string]$CacheDir)

    New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null

    # 1. Resolve latest .NET 11.0 Windows Desktop Runtime (x64) from official Microsoft release metadata
    $dotNetTarget = Join-Path $CacheDir "windowsdesktop-runtime-11-win-x64.exe"
    $releasesUrl = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json"
    Write-Host "    Querying $releasesUrl ..."
    $meta = Invoke-RestMethod -Uri $releasesUrl -TimeoutSec 20
    $latestRelease = $meta.releases | Where-Object { $_.'windowsdesktop' -and $_.'windowsdesktop'.files } | Select-Object -First 1
    if (-not $latestRelease) {
        throw "Could not find a .NET 11.0 windowsdesktop release entry in '$releasesUrl'."
    }
    $desktopFile = $latestRelease.'windowsdesktop'.files | Where-Object { $_.name -eq 'windowsdesktop-runtime-win-x64.exe' } | Select-Object -First 1
    if (-not $desktopFile -or [string]::IsNullOrWhiteSpace($desktopFile.url)) {
        throw "Could not resolve windowsdesktop-runtime-win-x64.exe from '$releasesUrl'."
    }
    $expectedSha512 = if ($desktopFile.hash) { $desktopFile.hash.Trim().ToLowerInvariant() } else { "" }
    $dotNetVer = $latestRelease.'windowsdesktop'.version

    $needDotNetDownload = $true
    if (Test-Path $dotNetTarget) {
        if (-not [string]::IsNullOrWhiteSpace($expectedSha512)) {
            $cachedHash = (Get-FileHash -Path $dotNetTarget -Algorithm SHA512).Hash.ToLowerInvariant()
            if ($cachedHash -eq $expectedSha512) {
                Assert-MicrosoftSignedBinary -FilePath $dotNetTarget
                Write-Host ("    Using cached .NET Desktop Runtime {0} ({1:N2} MB, SHA-512 verified)" -f $dotNetVer, ((Get-Item $dotNetTarget).Length / 1MB))
                $needDotNetDownload = $false
            }
        }
    }

    if ($needDotNetDownload) {
        Write-Host "    Downloading .NET Desktop Runtime $dotNetVer (x64)..."
        Download-FileWithRetry -Url $desktopFile.url -DestinationPath $dotNetTarget
        if (-not [string]::IsNullOrWhiteSpace($expectedSha512)) {
            $actualHash = (Get-FileHash -Path $dotNetTarget -Algorithm SHA512).Hash.ToLowerInvariant()
            if ($actualHash -ne $expectedSha512) {
                Remove-Item $dotNetTarget -Force -ErrorAction SilentlyContinue
                throw "SHA-512 verification failed for '$dotNetTarget'."
            }
        }
        Assert-MicrosoftSignedBinary -FilePath $dotNetTarget
        Write-Host ("    Verified .NET Desktop Runtime {0} ({1:N2} MB)" -f $dotNetVer, ((Get-Item $dotNetTarget).Length / 1MB))
    }

    # 2. Download & verify Windows App Runtime 1.8 (x64) standalone redistributable
    $winAppTarget = Join-Path $CacheDir "WindowsAppRuntimeInstall-1.8-x64.exe"
    $winAppUrl = "https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe"
    $needWinAppDownload = $true
    if (Test-Path $winAppTarget) {
        try {
            Assert-MicrosoftSignedBinary -FilePath $winAppTarget
            if ((Get-Item $winAppTarget).Length -gt 10MB) {
                Write-Host ("    Using cached Windows App Runtime 1.8 ({0:N2} MB, Authenticode verified)" -f ((Get-Item $winAppTarget).Length / 1MB))
                $needWinAppDownload = $false
            }
        }
        catch {
            Write-Host "    Cached Windows App Runtime binary failed validation; re-downloading..." -ForegroundColor Yellow
        }
    }

    if ($needWinAppDownload) {
        Write-Host "    Downloading Windows App Runtime 1.8 (x64)..."
        Download-FileWithRetry -Url $winAppUrl -DestinationPath $winAppTarget
        Assert-MicrosoftSignedBinary -FilePath $winAppTarget
        Write-Host ("    Verified Windows App Runtime 1.8 ({0:N2} MB)" -f ((Get-Item $winAppTarget).Length / 1MB))
    }
}

Write-Host "==> Building LumenSync $cleanVersion (Assembly/FileVersion $fourPartVersion)..." -ForegroundColor Cyan

Write-Host "==> 1. Stopping any running LumenSync processes..." -ForegroundColor Cyan
Get-Process -Name LumenSync, LumenSync.Host -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

Write-Host "==> 2. Generating trimmed Microsoft.Windows.SDK.NET.dll (WinUI/WinRT rooted)..." -ForegroundColor Cyan
if (Test-Path $trimTmp) { Remove-Item $trimTmp -Recurse -Force }
dotnet publish $appProj -p:Platform=x64 -c Release -r win-x64 -p:SelfContained=true -p:PublishTrimmed=true -p:TrimMode=partial -p:DebugType=none -p:DebugSymbols=false @versionProps -o $trimTmp
if ($LASTEXITCODE -ne 0) { throw "Trimmed WinRT SDK publish failed." }

$trimmedSdkDll = Join-Path $trimTmp "Microsoft.Windows.SDK.NET.dll"
if (-not (Test-Path $trimmedSdkDll)) { throw "Trimmed Microsoft.Windows.SDK.NET.dll not found." }
Write-Host ("    Trimmed Microsoft.Windows.SDK.NET.dll: {0:N2} MB" -f ((Get-Item $trimmedSdkDll).Length / 1MB))

Write-Host "==> 3. Clean-building framework-dependent LumenSync.Host & LumenSync.App (Release, x64)..." -ForegroundColor Cyan
dotnet clean $hostProj -p:Platform=x64 -c Release | Out-Null
dotnet build $hostProj -p:Platform=x64 -c Release -p:SelfContained=false @versionProps
if ($LASTEXITCODE -ne 0) { throw "LumenSync.Host build failed." }

dotnet clean $appProj -p:Platform=x64 -c Release | Out-Null
dotnet build $appProj -p:Platform=x64 -c Release -p:SelfContained=false @versionProps
if ($LASTEXITCODE -ne 0) { throw "LumenSync.App build failed." }

Write-Host "==> 4. Preparing compact staging directory (trimmed WinRT SDK, shared binaries, no PDBs, no WebView2)..." -ForegroundColor Cyan
if (Test-Path $stagingRoot) { Remove-Item $stagingRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $appStage | Out-Null

$appOut = Join-Path $repoRoot "src\LumenSync.App\bin\x64\Release\net11.0-windows10.0.22621.0\win-x64"
Get-ChildItem -Path $appOut -Exclude "*.pdb" | Copy-Item -Destination $appStage -Recurse -Force

# Ensure multi-role headless host files are present beside LumenSync.exe (zero duplicated DLLs!)
$hostOut = Join-Path $repoRoot "src\LumenSync.Host\bin\x64\Release\net11.0-windows10.0.22621.0\win-x64"
foreach ($hf in @("LumenSync.Host.exe", "LumenSync.Host.dll", "LumenSync.Host.deps.json", "LumenSync.Host.runtimeconfig.json")) {
    $srcFile = Join-Path $hostOut $hf
    if (Test-Path $srcFile) { Copy-Item $srcFile (Join-Path $appStage $hf) -Force }
}

# Swap in the safely trimmed Microsoft.Windows.SDK.NET.dll (~0.56 MB vs 24.88 MB)
Copy-Item $trimmedSdkDll (Join-Path $appStage "Microsoft.Windows.SDK.NET.dll") -Force

# Remove unused WebView2 & WindowsAppSDK projection binaries to minimize disk footprint
foreach ($unused in @(
    "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.Core.Projection.dll",
    "WebView2Loader.dll",
    "Microsoft.Security.Authentication.OAuth.Projection.dll",
    "Microsoft.Windows.ApplicationModel.Background.UniversalBGTask.dll",
    "Microsoft.Windows.Management.Deployment.Projection.dll"
)) {
    $uPath = Join-Path $appStage $unused
    if (Test-Path $uPath) { Remove-Item $uPath -Force }
}

# Strip any nested PDB files
Get-ChildItem -Path $stagingRoot -Recurse -Filter "*.pdb" | Remove-Item -Force

# Verify expected payload files exist in staging
foreach ($requiredFile in @(
    "LumenSync.exe",
    "LumenSync.dll",
    "LumenSync.Core.dll",
    "LumenSync.Hardware.dll",
    "LumenSync.Host.exe",
    "LumenSync.Host.dll",
    "Microsoft.Windows.SDK.NET.dll"
)) {
    if (-not (Test-Path (Join-Path $appStage $requiredFile))) {
        throw "Required staged binary missing: $requiredFile"
    }
}

$stageBytes = (Get-ChildItem -Path $stagingRoot -Recurse -File | Measure-Object -Property Length -Sum).Sum
Write-Host ("    Compact staged app payload: {0:N2} MB" -f ($stageBytes / 1MB))

if ($SkipSmokeTest) {
    Write-Host "==> 5. Skipping live GUI smoke test (-SkipSmokeTest specified)." -ForegroundColor Yellow
}
else {
    Write-Host "==> 5. Smoke-testing staged LumenSync.exe..." -ForegroundColor Cyan
    $crash = Join-Path $env:LOCALAPPDATA "LumenSync\crash.log"
    if (Test-Path $crash) { Remove-Item $crash -Force }
    $proc = Start-Process -FilePath (Join-Path $appStage "LumenSync.exe") -PassThru
    $ready = $false
    for ($i = 1; $i -le 8; $i++) {
        Start-Sleep -Seconds 1
        $proc.Refresh()
        if ($proc.HasExited) { throw "Staged LumenSync.exe exited prematurely with code $($proc.ExitCode)" }
        if ($proc.MainWindowHandle -ne 0) {
            Write-Host ("    Smoke test passed in {0}s (Title='{1}', RAM={2:N1} MB)" -f $i, $proc.MainWindowTitle, ($proc.WorkingSet64 / 1MB))
            $ready = $true
            break
        }
    }
    if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
    Get-Process -Name LumenSync, LumenSync.Host -ErrorAction SilentlyContinue | Stop-Process -Force
    if (Test-Path $crash) { throw "crash.log detected during staged smoke test: $(Get-Content $crash -Raw)" }
    if (-not $ready) { throw "Staged LumenSync.exe window did not become ready." }
}

if ($CreatePortableZip) {
    Write-Host "==> 6. Packaging compact portable ZIP archive..." -ForegroundColor Cyan
    $portableZip = Join-Path $distDir "LumenSync-Portable-$cleanVersion-x64.zip"
    if (Test-Path $portableZip) { Remove-Item $portableZip -Force }
    Compress-Archive -Path (Join-Path $appStage "*") -DestinationPath $portableZip -CompressionLevel Optimal
    $zipInfo = Get-Item $portableZip
    Write-Host ("    Portable archive: {0} ({1:N2} MB)" -f $zipInfo.FullName, ($zipInfo.Length / 1MB))
}

Write-Host "==> 7. Locating Inno Setup 6 compiler (ISCC.exe)..." -ForegroundColor Cyan
$iscc = $null
if (-not [string]::IsNullOrWhiteSpace($IsccPath)) {
    if (-not (Test-Path $IsccPath)) {
        throw "Specified IsccPath was not found: $IsccPath"
    }
    $iscc = $IsccPath
}
else {
    $isccCandidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    )
    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) {
        $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($cmd) { $iscc = $cmd.Source }
    }
}
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) was not found. Install Inno Setup 6.6+ (6.7+ recommended) and re-run."
}
Write-Host "    Using: $iscc"

$issPath = Join-Path $PSScriptRoot "LumenSync.iss"

Write-Host "==> 8. Compiling Online Windows 11 dark-mode installer..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$cleanVersion" "/DStagingDir=$stagingRoot" "/DInstallerVariant=Online" $issPath
if ($LASTEXITCODE -ne 0) { throw "ISCC compilation failed for Online installer." }

$offlineSetupExe = $null
if ($BuildOfflineInstaller) {
    $resolvedPrereqsDir = if ([string]::IsNullOrWhiteSpace($PrereqCacheDir)) {
        Join-Path $distDir "prereqs"
    } else {
        $PrereqCacheDir
    }

    Write-Host "==> 9. Preparing verified offline Microsoft prerequisites (.NET 11 Desktop + Windows App Runtime 1.8)..." -ForegroundColor Cyan
    Ensure-OfflinePrerequisites -CacheDir $resolvedPrereqsDir

    Write-Host "==> 10. Compiling Offline all-in-one Windows 11 dark-mode installer..." -ForegroundColor Cyan
    & $iscc "/DAppVersion=$cleanVersion" "/DStagingDir=$stagingRoot" "/DInstallerVariant=Offline" "/DPrereqsDir=$resolvedPrereqsDir" $issPath
    if ($LASTEXITCODE -ne 0) { throw "ISCC compilation failed for Offline installer." }

    $offlineSetupExe = Join-Path $distDir "LumenSync-Setup-Offline-$cleanVersion-x64.exe"
}

# Clean up temporary staging & trim directories
Remove-Item $trimTmp, $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue

$setupExe = Join-Path $distDir "LumenSync-Setup-$cleanVersion-x64.exe"
$exeInfo = Get-Item $setupExe
Write-Host ""
Write-Host ("SUCCESS (Online):  {0} ({1:N2} MB)" -f $exeInfo.FullName, ($exeInfo.Length / 1MB)) -ForegroundColor Green
if ($offlineSetupExe -and (Test-Path $offlineSetupExe)) {
    $offlineInfo = Get-Item $offlineSetupExe
    Write-Host ("SUCCESS (Offline): {0} ({1:N2} MB)" -f $offlineInfo.FullName, ($offlineInfo.Length / 1MB)) -ForegroundColor Green
}
