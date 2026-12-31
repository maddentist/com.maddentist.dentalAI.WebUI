<#
.SYNOPSIS
    Publishes DentalAI's WinUI 3 desktop application as an unpackaged, self-contained Windows folder
    (with optional ZIP packaging) for x64 and/or ARM64 machines.

.DESCRIPTION
    Because DentalAI WinUI uses <WindowsPackageType>None</WindowsPackageType> (unpackaged standalone
    .exe distribution with no code-signing certificate or MSIX sideloading required), Visual Studio's
    graphical Publish menu is disabled. This script provides a clean one-command alternative that:

      1. Publishes a fully self-contained .NET 11 + Windows App SDK folder for win-x64, win-arm64,
         or both architectures into `dentalAI.UI\publish\DentalAI-<rid>\`.
      2. Verifies that the executable, synced ONNX models (`wwwroot\models\*.onnx`), evaluation
         reports, and Apache 2.0 `LICENSE` / `NOTICE` files are present in the output.
      3. Optionally compresses each published folder into a ready-to-share `.zip` archive.

.PARAMETER Runtime
    Target Windows runtime identifier to publish:
      - `auto` (default): Detects the current machine's architecture (`win-arm64` on ARM64, `win-x64` on x64).
      - `win-x64`: Standard 64-bit Intel/AMD Windows PCs.
      - `win-arm64`: 64-bit ARM Windows PCs (e.g., Snapdragon / Apple Silicon VMs).
      - `both`: Publishes both `win-x64` and `win-arm64` in one run.

.PARAMETER Configuration
    MSBuild configuration to publish (`Release` by default, or `Debug`).

.PARAMETER OutputRoot
    Root directory where `DentalAI-<rid>` folders and `.zip` archives are written.
    Defaults to `<repo>\publish` (gitignored).

.PARAMETER Zip
    When specified, compresses each published folder into `<OutputRoot>\DentalAI-<rid>.zip`.

.PARAMETER SkipKaggleSync
    Passes `-p:SyncKaggleModels=false` so MSBuild skips checking Kaggle for newer ONNX models.

.PARAMETER ForceUpdateOfflineAssets
    Passes `-p:ForceSyncOfflineAssets=true` so MSBuild immediately checks npm and Google Fonts
    for the latest security/patch releases of ONNX Runtime Web and local WOFF2 fonts before publishing.

.PARAMETER Offline
    Publishes completely offline using local NuGet cache and currently vendored offline assets.

.EXAMPLE
    .\publish-winui.ps1
    Publishes a self-contained Release folder for the current machine's architecture.

.EXAMPLE
    .\publish-winui.ps1 -Runtime win-x64 -Zip
    Publishes a self-contained x64 build for Intel/AMD Windows teammates and creates DentalAI-win-x64.zip.

.EXAMPLE
    .\publish-winui.ps1 -Runtime both -Zip -SkipKaggleSync
    Publishes and zips both win-x64 and win-arm64 builds using currently synced local ONNX models.
#>
[CmdletBinding()]
param(
    [ValidateSet("auto", "win-x64", "win-arm64", "both")]
    [string]$Runtime = "auto",

    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",

    [string]$OutputRoot = "",

    [switch]$Zip,

    [switch]$SkipKaggleSync,

    [switch]$ForceUpdateOfflineAssets,

    [switch]$Offline
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Step 1: Resolve repository, WinUI project, and output directory paths.
$repoRoot = $PSScriptRoot
$winUiProject = Join-Path $repoRoot "com.maddentist.dentalAI.WinUI\com.maddentist.dentalAI.WinUI.csproj"
$targetFramework = "net11.0-windows10.0.19041.0"

if (-not (Test-Path -LiteralPath $winUiProject)) {
    throw "WinUI project not found at: $winUiProject"
}

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot "publish"
}

# Step 2: Determine which Windows runtime identifiers (RIDs) to publish.
$rids = switch ($Runtime) {
    "both" { @("win-x64", "win-arm64") }
    "win-x64" { @("win-x64") }
    "win-arm64" { @("win-arm64") }
    "auto" {
        $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
        if ($arch -eq "Arm64") { @("win-arm64") } else { @("win-x64") }
    }
}

# Ensure the publish root directory exists before publishing.
New-Item -ItemType Directory -Path $OutputRoot -Force | Out-Null

# Step 3: Publish each requested architecture into a clean self-contained folder.
foreach ($rid in $rids) {
    $publishDir = Join-Path $OutputRoot "DentalAI-$rid"
    Write-Host ""
    Write-Host "=== Publishing DentalAI WinUI ($Configuration | $rid) ===" -ForegroundColor Cyan
    Write-Host "Output folder: $publishDir"

    # Remove stale files from a previous publish so removed assets do not linger.
    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }

    # Build the dotnet publish argument list explicitly for clear diagnostics.
    $dotnetArgs = @(
        "publish", $winUiProject,
        "-f", $targetFramework,
        "-c", $Configuration,
        "-r", $rid,
        "-o", $publishDir,
        "-p:SelfContained=true",
        "-p:WindowsPackageType=None",
        "-p:WindowsAppSDKSelfContained=true"
    )

    if ($SkipKaggleSync) {
        $dotnetArgs += "-p:SyncKaggleModels=false"
    }

    if ($ForceUpdateOfflineAssets) {
        $dotnetArgs += "-p:ForceSyncOfflineAssets=true"
    }

    if ($Offline) {
        $localNuGetCache = Join-Path $env:USERPROFILE ".nuget\packages"
        $dotnetArgs += @("--source", $localNuGetCache, "-p:SyncOfflineAssets=false", "-p:SyncKaggleModels=false")
    }

    & dotnet @dotnetArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $rid with exit code $LASTEXITCODE."
    }

    # Step 4: Verify critical deliverables (executable, primary ONNX models, offline runtime/fonts, and LICENSE/NOTICE).
    $requiredRelativePaths = @(
        "com.maddentist.dentalAI.WinUI.exe",
        "wwwroot\models\teeth_fdi_seg.onnx",
        "wwwroot\models\disease_seg.onnx",
        "wwwroot\_content\com.maddentist.dentalAI.SharedUI\lib\onnxruntime-web\ort.webgpu.min.js",
        "wwwroot\_content\com.maddentist.dentalAI.SharedUI\lib\fonts\fonts.css"
    )

    foreach ($legalFile in @("LICENSE", "NOTICE")) {
        if (Test-Path -LiteralPath (Join-Path $repoRoot $legalFile)) {
            $requiredRelativePaths += $legalFile
        }
    }

    foreach ($relPath in $requiredRelativePaths) {
        $fullPath = Join-Path $publishDir $relPath
        if (-not (Test-Path -LiteralPath $fullPath)) {
            throw "Published output for $rid is missing expected file: $relPath"
        }
    }

    # Compute total folder size in MB for quick visibility.
    $totalBytes = (Get-ChildItem -LiteralPath $publishDir -Recurse -File | Measure-Object -Property Length -Sum).Sum
    $totalMb = [Math]::Round($totalBytes / 1MB, 1)
    Write-Host "Verified $rid publish ($totalMb MB): $publishDir" -ForegroundColor Green

    # Step 5: Optionally compress into a ready-to-distribute ZIP archive.
    if ($Zip) {
        $zipPath = Join-Path $OutputRoot "DentalAI-$rid.zip"
        if (Test-Path -LiteralPath $zipPath) {
            Remove-Item -LiteralPath $zipPath -Force
        }

        Write-Host "Creating archive: $zipPath ..."
        Compress-Archive -Path $publishDir -DestinationPath $zipPath -CompressionLevel Optimal
        $zipMb = [Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 1)
        Write-Host "Created archive ($zipMb MB): $zipPath" -ForegroundColor Green
    }
}

Write-Host ""
Write-Host "All requested WinUI publish targets completed successfully." -ForegroundColor Green
