<#
.SYNOPSIS
    Vendors and keeps up to date DentalAI's offline browser-side runtime assets (ONNX Runtime Web
    and local Roboto / Material Symbols Rounded WOFF2 fonts) at build time.

.DESCRIPTION
    Invoked automatically `BeforeBuild` by `dentalAI.UI/Directory.Build.targets` (and runnable
    manually before releases or security patch updates). Guarantees two complementary goals:

      1. 100% Offline Runtime:
         - Copies `ort.webgpu.min.js` plus companion WebGPU/WASM `.mjs` and `.wasm` binaries into
           `com.maddentist.dentalAI.SharedUI/wwwroot/lib/onnxruntime-web/`.
         - Downloads subsetted WOFF2 files for `Roboto` (400/500/700) and `Material Symbols Rounded`
           (exact icon list from `offline-assets.json`) and generates a self-contained local stylesheet
           at `com.maddentist.dentalAI.SharedUI/wwwroot/lib/fonts/fonts.css`.
      2. Automatic Security & Patch Updates at Build Time:
         - Queries the official npm registry (`https://registry.npmjs.org/onnxruntime-web/latest`)
           on a configurable cooldown (default 24 hours, or immediately with `-Force`).
         - Verifies the downloaded npm tarball's SHA-512 integrity hash against npm's published
           `dist.integrity` before extracting any files.
         - Automatically re-fetches the Material Symbols WOFF2 subset whenever `offline-assets.json`
           adds or removes an icon, bypassing the cooldown timer.
         - Degrades gracefully to warnings (exit 0) when the build machine is offline as long as
           local vendored assets already exist, unless `-Strict` is specified.

.PARAMETER CooldownHours
    Minimum hours between remote npm / Google Fonts update checks when local assets exist and
    `offline-assets.json` has not changed (default: value from `offline-assets.json`, typically 24).

.PARAMETER Force
    Bypasses the cooldown timer and re-checks / re-downloads the latest ONNX Runtime Web release
    and local WOFF2 font subsets immediately.

.PARAMETER CheckOnly
    Queries npm for the latest `onnxruntime-web` version and compares it with the locally vendored
    version without modifying any files.

.PARAMETER Strict
    Fails the script (exit 1) if network access is unavailable or any asset sync step fails,
    even when previously vendored local assets are present.

.PARAMETER Quiet
    Suppresses informational `[OfflineAssets]` log messages (warnings and errors are still emitted).

.EXAMPLE
    .\sync-offline-assets.ps1
    Checks for updates (respecting the 24-hour cooldown) and ensures all local offline assets exist.

.EXAMPLE
    .\sync-offline-assets.ps1 -Force
    Immediately updates ONNX Runtime Web to the latest npm security/patch release and refreshes local fonts.

.EXAMPLE
    .\sync-offline-assets.ps1 -CheckOnly
    Reports whether a newer ONNX Runtime Web version is available on npm without downloading.
#>
[CmdletBinding()]
param(
    [int]$CooldownHours = -1,
    [switch]$Force,
    [switch]$CheckOnly,
    [switch]$Strict,
    [switch]$Quiet
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Enforce TLS 1.2+ for npm registry and Google Fonts HTTPS connections in Windows PowerShell 5.1.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

# ---------------------------------------------------------------------------
# Logging & Utility Helpers
# ---------------------------------------------------------------------------

function Write-SyncInfo {
    param([string]$Message)
    if (-not $Quiet) {
        Write-Host "[OfflineAssets] $Message"
    }
}

function Write-SyncWarn {
    param([string]$Message)
    Write-Warning "[OfflineAssets] $Message"
}

function Read-Utf8Json {
    param([string]$Path)
    $raw = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    return $raw | ConvertFrom-Json
}

function Write-Utf8Atomic {
    param(
        [string]$Path,
        [string]$Content
    )
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    $tmp = "$Path.$([Guid]::NewGuid().ToString('N')).tmp"
    [System.IO.File]::WriteAllText($tmp, $Content, (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmp -Destination $Path -Force
}

function Get-Sha256Hex {
    param([string]$Text)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
        $hash = $sha.ComputeHash($bytes)
        return ([BitConverter]::ToString($hash)).Replace("-", "").ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Get-FileSha512Base64 {
    param([string]$FilePath)
    $sha = [System.Security.Cryptography.SHA512]::Create()
    $stream = [System.IO.File]::OpenRead($FilePath)
    try {
        $hash = $sha.ComputeHash($stream)
        return [Convert]::ToBase64String($hash)
    }
    finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}

# ---------------------------------------------------------------------------
# Step 1: Load offline-assets.json & Resolve Target Directories
# ---------------------------------------------------------------------------
$repoRoot = $PSScriptRoot
$configPath = Join-Path $repoRoot "offline-assets.json"
if (-not (Test-Path -LiteralPath $configPath)) {
    throw "Missing offline-assets.json at: $configPath"
}

$cfg = Read-Utf8Json -Path $configPath
$effectiveCooldownHours = if ($CooldownHours -ge 0) { $CooldownHours } elseif ($null -ne $cfg.PSObject.Properties['cooldownHours']) { [int]$cfg.cooldownHours } else { 24 }

$sharedLibRoot = Join-Path $repoRoot "com.maddentist.dentalAI.SharedUI\wwwroot\lib"
$ortDir = Join-Path $sharedLibRoot "onnxruntime-web"
$fontsDir = Join-Path $sharedLibRoot "fonts"
$ortManifestPath = Join-Path $ortDir "manifest.json"
$fontsManifestPath = Join-Path $fontsDir "manifest.json"
$fontsCssPath = Join-Path $fontsDir "fonts.css"
$stampPath = Join-Path $repoRoot "com.maddentist.dentalAI.SharedUI\obj\offline-assets-sync.stamp.json"

$ortPackage = [string]$cfg.onnxRuntimeWeb.packageName
$ortDistTag = [string]$cfg.onnxRuntimeWeb.distTag
$ortEntryScript = if ($null -ne $cfg.onnxRuntimeWeb.PSObject.Properties['entryScript'] -and -not [string]::IsNullOrWhiteSpace([string]$cfg.onnxRuntimeWeb.entryScript)) {
    [string]$cfg.onnxRuntimeWeb.entryScript
} else {
    "ort.webgpu.min.js"
}

$robotoWeights = @($cfg.fonts.robotoWeights | ForEach-Object { [int]$_ })
$iconNames = @($cfg.fonts.materialSymbolIcons | ForEach-Object { [string]$_ })

# Verify icons are sorted strictly alphabetically (Google Fonts icon_names API requirement).
$sortedIcons = @($iconNames | Sort-Object)
if (($iconNames -join ",") -ne ($sortedIcons -join ",")) {
    throw "offline-assets.json -> fonts.materialSymbolIcons must be in strict alphabetical order."
}

$fontsFingerprint = Get-Sha256Hex -Text (($robotoWeights -join ";") + "|" + ($iconNames -join ","))

# Check whether local offline assets are currently complete on disk.
$ortLocalReady = (Test-Path -LiteralPath (Join-Path $ortDir "ort.webgpu.min.js")) -and
                 (Test-Path -LiteralPath $ortManifestPath)
$fontsLocalReady = (Test-Path -LiteralPath $fontsCssPath) -and (Test-Path -LiteralPath $fontsManifestPath)

$fontsFingerprintMatches = $false
if ($fontsLocalReady) {
    try {
        $fm = Read-Utf8Json -Path $fontsManifestPath
        if ($null -ne $fm.PSObject.Properties['fingerprint'] -and [string]$fm.fingerprint -eq $fontsFingerprint) {
            $fontsFingerprintMatches = $true
        }
    }
    catch {
        $fontsFingerprintMatches = $false
    }
}

$currentOrtVersion = ""
if ($ortLocalReady) {
    try {
        $om = Read-Utf8Json -Path $ortManifestPath
        if ($null -ne $om.PSObject.Properties['version']) {
            $currentOrtVersion = [string]$om.version
        }
    }
    catch {
        $currentOrtVersion = ""
    }
}

# ---------------------------------------------------------------------------
# Step 2: Fast-Path Cooldown Check (Zero Network Latency During Normal F5 Builds)
# ---------------------------------------------------------------------------
if (-not $Force -and -not $CheckOnly -and $ortLocalReady -and $fontsLocalReady -and $fontsFingerprintMatches -and (Test-Path -LiteralPath $stampPath)) {
    try {
        $stamp = Read-Utf8Json -Path $stampPath
        if ($null -ne $stamp.PSObject.Properties['checkedAtUtc']) {
            $lastChecked = [DateTimeOffset]::Parse([string]$stamp.checkedAtUtc)
            $elapsedHours = ([DateTimeOffset]::UtcNow - $lastChecked).TotalHours
            if ($elapsedHours -lt $effectiveCooldownHours) {
                Write-SyncInfo "Using cached offline assets (onnxruntime-web v$currentOrtVersion, $($iconNames.Count) icons; next update check in $([Math]::Round($effectiveCooldownHours - $elapsedHours, 1))h)."
                exit 0
            }
        }
    }
    catch {
        # Corrupted stamp -> proceed with a fresh check.
    }
}

# ---------------------------------------------------------------------------
# Step 3: Sync ONNX Runtime Web from npm Registry (with SHA-512 Integrity Check)
# ---------------------------------------------------------------------------
$anyFailure = $false
$latestOrtVersion = $currentOrtVersion

try {
    $npmUrl = "https://registry.npmjs.org/$ortPackage/$ortDistTag"
    Write-SyncInfo "Checking npm for latest $ortPackage ($ortDistTag)..."
    $pkgMeta = Invoke-RestMethod -Uri $npmUrl -Method Get -TimeoutSec 20 -Headers @{ "Accept" = "application/json" }

    $latestOrtVersion = [string]$pkgMeta.version
    $tarballUrl = [string]$pkgMeta.dist.tarball
    $expectedIntegrity = if ($null -ne $pkgMeta.dist.PSObject.Properties['integrity']) { [string]$pkgMeta.dist.integrity } else { "" }

    if ($CheckOnly) {
        if ($currentOrtVersion -eq $latestOrtVersion -and $ortLocalReady) {
            Write-SyncInfo "ONNX Runtime Web is up to date (v$currentOrtVersion)."
        }
        else {
            $installedLabel = if ([string]::IsNullOrWhiteSpace($currentOrtVersion)) { "none" } else { "v$currentOrtVersion" }
            Write-SyncInfo "ONNX Runtime Web update available: installed=$installedLabel -> latest=v$latestOrtVersion"
        }
    }
    elseif ($Force -or -not $ortLocalReady -or $currentOrtVersion -ne $latestOrtVersion) {
        Write-SyncInfo "Downloading $ortPackage v$latestOrtVersion from npm..."
        $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("dentalai-ort-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

        try {
            $tgzPath = Join-Path $tempRoot "package.tgz"
            Invoke-WebRequest -Uri $tarballUrl -OutFile $tgzPath -TimeoutSec 60 -UseBasicParsing

            # Supply-chain integrity check: verify SHA-512 digest matches npm's dist.integrity.
            if ($expectedIntegrity.StartsWith("sha512-", [System.StringComparison]::OrdinalIgnoreCase)) {
                $expectedHash = $expectedIntegrity.Substring(7)
                $actualHash = Get-FileSha512Base64 -FilePath $tgzPath
                if ($actualHash -ne $expectedHash) {
                    throw "SHA-512 integrity mismatch for $ortPackage v$latestOrtVersion! Expected '$expectedHash', got '$actualHash'."
                }
                Write-SyncInfo "Verified SHA-512 integrity of $ortPackage v$latestOrtVersion."
            }

            # Extract npm tarball using Windows built-in tar.exe into temporary staging directory.
            $extractDir = Join-Path $tempRoot "extracted"
            New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
            & tar -xzf $tgzPath -C $extractDir
            if ($LASTEXITCODE -ne 0) {
                throw "tar extraction failed with exit code $LASTEXITCODE."
            }

            $pkgDistDir = Join-Path $extractDir "package\dist"
            $entrySrcPath = Join-Path $pkgDistDir $ortEntryScript
            if (-not (Test-Path -LiteralPath $entrySrcPath)) {
                throw "Extracted tarball is missing package/dist/$ortEntryScript."
            }

            # Auto-detect the exact WASM glue module (e.g. ort-wasm-simd-threaded.asyncify.mjs)
            # referenced by ort.webgpu.min.js so future npm updates work automatically and unused
            # multi-ten-MB .wasm variants are not bundled.
            $entryContent = [System.IO.File]::ReadAllText($entrySrcPath, [System.Text.Encoding]::UTF8)
            $mjsMatches = @([regex]::Matches($entryContent, 'ort-wasm[a-z0-9._-]+\.mjs') | ForEach-Object { $_.Value } | Sort-Object -Unique)
            if ($mjsMatches.Count -eq 0) {
                throw "Could not detect an ort-wasm*.mjs module reference inside $ortEntryScript."
            }

            $primaryMjsName = $mjsMatches[0]
            $primaryWasmName = [System.IO.Path]::ChangeExtension($primaryMjsName, ".wasm")
            # Copy the ES module glue under a .js extension so Windows BlazorWebView serves it as
            # text/javascript (BlazorWebView serves .mjs as application/octet-stream, breaking import()).
            $primaryJsAlias = [System.IO.Path]::ChangeExtension($primaryMjsName, ".js")

            $primaryMjsSrc = Join-Path $pkgDistDir $primaryMjsName
            $primaryWasmSrc = Join-Path $pkgDistDir $primaryWasmName
            if (-not (Test-Path -LiteralPath $primaryMjsSrc) -or -not (Test-Path -LiteralPath $primaryWasmSrc)) {
                throw "Extracted tarball is missing required WASM pair: $primaryMjsName / $primaryWasmName."
            }

            # Recreate target folder cleanly with only the entry script, .js glue alias, and .wasm binary.
            New-Item -ItemType Directory -Path $ortDir -Force | Out-Null
            Get-ChildItem -LiteralPath $ortDir -File | Remove-Item -Force

            $copiedFiles = New-Object System.Collections.Generic.List[string]
            Copy-Item -LiteralPath $entrySrcPath -Destination (Join-Path $ortDir $ortEntryScript) -Force
            $copiedFiles.Add($ortEntryScript)

            Copy-Item -LiteralPath $primaryMjsSrc -Destination (Join-Path $ortDir $primaryJsAlias) -Force
            $copiedFiles.Add($primaryJsAlias)

            Copy-Item -LiteralPath $primaryWasmSrc -Destination (Join-Path $ortDir $primaryWasmName) -Force
            $copiedFiles.Add($primaryWasmName)

            # Copy upstream MIT LICENSE file alongside the vendored runtime.
            $pkgLicense = Join-Path $extractDir "package\LICENSE"
            if (Test-Path -LiteralPath $pkgLicense) {
                Copy-Item -LiteralPath $pkgLicense -Destination (Join-Path $ortDir "LICENSE") -Force
            }

            $ortManifest = [ordered]@{
                package     = $ortPackage
                version     = $latestOrtVersion
                integrity   = $expectedIntegrity
                entryScript = $ortEntryScript
                mjsFile     = $primaryJsAlias
                wasmFile    = $primaryWasmName
                syncedAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
                files       = @($copiedFiles | Sort-Object)
            } | ConvertTo-Json -Depth 4
            Write-Utf8Atomic -Path $ortManifestPath -Content $ortManifest

            $ortLocalReady = $true
            $currentOrtVersion = $latestOrtVersion
            Write-SyncInfo "Updated vendored $ortPackage to v$latestOrtVersion ($($copiedFiles.Count) files)."
        }
        finally {
            if (Test-Path -LiteralPath $tempRoot) {
                Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }
    else {
        Write-SyncInfo "Vendored $ortPackage v$currentOrtVersion is already the latest npm release."
    }
}
catch {
    $anyFailure = $true
    if ($ortLocalReady -and -not $Strict) {
        Write-SyncWarn "Could not check/update $ortPackage online ($($_.Exception.Message)). Continuing with local vendored v$currentOrtVersion."
    }
    else {
        throw "Failed to sync $ortPackage and no local offline copy is available: $($_.Exception.Message)"
    }
}

# ---------------------------------------------------------------------------
# Step 4: Sync Local Roboto & Material Symbols Rounded WOFF2 Fonts
# ---------------------------------------------------------------------------
if (-not $CheckOnly -and ($Force -or -not $fontsLocalReady -or -not $fontsFingerprintMatches)) {
    try {
        Write-SyncInfo "Downloading local WOFF2 subsets for Roboto ($($robotoWeights -join ',')) and Material Symbols ($($iconNames.Count) icons)..."

        # Modern Chrome User-Agent ensures Google Fonts CSS2 serves compact WOFF2 font binaries.
        $chromeHeaders = @{
            "User-Agent" = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
        }

        $robotoCssUrl = "https://fonts.googleapis.com/css2?family=Roboto:wght@$($robotoWeights -join ';')&display=swap"
        $iconsCssUrl = "https://fonts.googleapis.com/css2?family=Material+Symbols+Rounded:opsz,wght,FILL,GRAD@24,500,0,0&icon_names=$($iconNames -join ',')&display=swap"

        $robotoCss = (Invoke-WebRequest -Uri $robotoCssUrl -Headers $chromeHeaders -TimeoutSec 20 -UseBasicParsing).Content
        $iconsCss = (Invoke-WebRequest -Uri $iconsCssUrl -Headers $chromeHeaders -TimeoutSec 20 -UseBasicParsing).Content

        $stageFontsDir = Join-Path ([System.IO.Path]::GetTempPath()) ("dentalai-fonts-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $stageFontsDir -Force | Out-Null

        try {
            $downloadedFontFiles = New-Object System.Collections.Generic.List[string]

            # Helper to download every external URL in a Google Fonts CSS snippet and rewrite to local relative paths.
            $localizeCss = {
                param([string]$CssText, [string]$Prefix)
                $urlMatches = [regex]::Matches($CssText, 'url\((https://[^)\s"'']+)\)')
                $rewritten = $CssText
                $seenUrls = New-Object System.Collections.Generic.HashSet[string]
                $idx = 0

                foreach ($m in $urlMatches) {
                    $fontUrl = $m.Groups[1].Value
                    if (-not $seenUrls.Add($fontUrl)) { continue }
                    $idx++
                    $ext = if ($fontUrl -match '\.(woff2|woff|ttf|otf)(\?|$)') { $Matches[1] } else { "woff2" }
                    $shortHash = (Get-Sha256Hex -Text $fontUrl).Substring(0, 8)
                    $localName = "$Prefix-$idx-$shortHash.$ext"
                    $destFile = Join-Path $stageFontsDir $localName

                    Invoke-WebRequest -Uri $fontUrl -Headers $chromeHeaders -OutFile $destFile -TimeoutSec 30 -UseBasicParsing
                    $downloadedFontFiles.Add($localName)
                    $rewritten = $rewritten.Replace($fontUrl, "./$localName")
                }

                return $rewritten
            }

            $localRobotoCss = & $localizeCss $robotoCss "roboto"
            $localIconsCss = & $localizeCss $iconsCss "material-symbols"

            if ($downloadedFontFiles.Count -eq 0) {
                throw "No WOFF2 font files were discovered in Google Fonts CSS responses."
            }

            # Swap staged font files into SharedUI/wwwroot/lib/fonts/ cleanly.
            New-Item -ItemType Directory -Path $fontsDir -Force | Out-Null
            Get-ChildItem -LiteralPath $fontsDir -File | Remove-Item -Force
            foreach ($fName in $downloadedFontFiles) {
                Copy-Item -LiteralPath (Join-Path $stageFontsDir $fName) -Destination (Join-Path $fontsDir $fName) -Force
            }

            $combinedCss = @"
/* Auto-generated offline font stylesheet by sync-offline-assets.ps1.
   Bundles Roboto (weights $($robotoWeights -join ', ')) and Material Symbols Rounded ($($iconNames.Count) icons) locally. */

$localRobotoCss

$localIconsCss
"@
            Write-Utf8Atomic -Path $fontsCssPath -Content $combinedCss

            $fontsManifest = [ordered]@{
                fingerprint = $fontsFingerprint
                iconCount   = $iconNames.Count
                icons       = $iconNames
                files       = @($downloadedFontFiles)
                syncedAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
            } | ConvertTo-Json -Depth 4
            Write-Utf8Atomic -Path $fontsManifestPath -Content $fontsManifest

            $fontsLocalReady = $true
            Write-SyncInfo "Bundled $($downloadedFontFiles.Count) local WOFF2 font file(s) for offline use."
        }
        finally {
            if (Test-Path -LiteralPath $stageFontsDir) {
                Remove-Item -LiteralPath $stageFontsDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }
    catch {
        $anyFailure = $true
        if ($fontsLocalReady -and -not $Strict) {
            Write-SyncWarn "Could not refresh local WOFF2 fonts online ($($_.Exception.Message)). Continuing with existing local fonts."
        }
        else {
            throw "Failed to bundle local WOFF2 fonts and no offline copy exists: $($_.Exception.Message)"
        }
    }
}

# ---------------------------------------------------------------------------
# Step 5: Persist Cooldown Stamp When Online Check Succeeded
# ---------------------------------------------------------------------------
if (-not $CheckOnly -and -not $anyFailure) {
    $stampJson = [ordered]@{
        checkedAtUtc   = [DateTimeOffset]::UtcNow.ToString("O")
        onnxRuntimeWeb = $currentOrtVersion
        fontsHash      = $fontsFingerprint
    } | ConvertTo-Json -Depth 3
    Write-Utf8Atomic -Path $stampPath -Content $stampJson
}

if ($Strict -and $anyFailure) {
    exit 1
}
