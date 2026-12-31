<#
.SYNOPSIS
    Self-contained Kaggle ONNX model & evaluation report sync script for GitHub Actions CI
    inside the `dentalAI.UI` repository.

.DESCRIPTION
    Downloads the latest trained ONNX models (`teeth_fdi_seg.onnx`, `disease_seg.onnx`, optional
    `disease_crop_cls.onnx`) and evaluation reports (`fdi_eval_report.json`, `disease_eval_report.json`,
    `disease_crop_eval_report.json`) directly from Kaggle's REST API into
    `com.maddentist.dentalAI.WebUI/wwwroot/models/` and writes `models_metadata.json` so
    `generate-version.ps1` automatically detects the latest Kaggle AI model version (`xx`).

    Supports all standard Kaggle secret formats (checked in priority order):
      1. `KAGGLE_JSON` environment variable containing raw `kaggle.json` (`{"username":"...","key":"..."}` or `KGAT_*` key)
      2. `KAGGLE_API_TOKEN` environment variable (`KGAT_*` Bearer token)
      3. `KAGGLE_USERNAME` + `KAGGLE_KEY` environment variables (Basic or Bearer auth)

.PARAMETER UserName
    Kaggle account username owning the training notebook (default: "mathieuderbanne").

.PARAMETER KernelSlug
    Kaggle notebook slug containing exported `.onnx` and evaluation JSON outputs (default: "dentalai").

.PARAMETER Strict
    When specified, fails with a non-zero exit code if credentials are missing or download fails.
#>
[CmdletBinding()]
param(
    [string]$UserName = "mathieuderbanne",
    [string]$KernelSlug = "dentalai",
    [switch]$Strict
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

# Ensure TLS 1.2+ on Windows PowerShell 5.1.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$uiModelsDir = Join-Path $PSScriptRoot "com.maddentist.dentalAI.WebUI\wwwroot\models"
$requiredModels = @("teeth_fdi_seg.onnx", "disease_seg.onnx")
$optionalModels = @("disease_crop_cls.onnx")
$optionalReports = @("fdi_eval_report.json", "disease_eval_report.json", "disease_crop_eval_report.json")

<#
.SYNOPSIS
    Builds Kaggle HTTP Authorization headers from CI environment secrets.
#>
function Get-CiKaggleAuthHeaders {
    if (-not [string]::IsNullOrWhiteSpace($env:KAGGLE_JSON)) {
        $creds = $env:KAGGLE_JSON | ConvertFrom-Json
        if ($creds.key -and $creds.key.ToString().StartsWith("KGAT_")) {
            return @{ Authorization = "Bearer $($creds.key)"; Accept = "application/json" }
        }
        if ($creds.username -and $creds.key) {
            $b64 = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("$($creds.username):$($creds.key)"))
            return @{ Authorization = "Basic $b64"; Accept = "application/json" }
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($env:KAGGLE_API_TOKEN)) {
        return @{ Authorization = "Bearer $($env:KAGGLE_API_TOKEN.Trim())"; Accept = "application/json" }
    }

    if (-not [string]::IsNullOrWhiteSpace($env:KAGGLE_USERNAME) -and -not [string]::IsNullOrWhiteSpace($env:KAGGLE_KEY)) {
        if ($env:KAGGLE_KEY.StartsWith("KGAT_")) {
            return @{ Authorization = "Bearer $($env:KAGGLE_KEY.Trim())"; Accept = "application/json" }
        }
        $b64 = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("$($env:KAGGLE_USERNAME):$($env:KAGGLE_KEY)"))
        return @{ Authorization = "Basic $b64"; Accept = "application/json" }
    }

    return $null
}

# Step 1: Resolve credentials from GitHub Actions secrets.
$headers = Get-CiKaggleAuthHeaders
if ($null -eq $headers) {
    $msg = "[KaggleSync-CI] No Kaggle secret found (KAGGLE_JSON / KAGGLE_API_TOKEN / KAGGLE_USERNAME+KAGGLE_KEY)."
    if ($Strict) {
        throw $msg
    }
    Write-Warning "$msg Using models already present in repository."
    exit 0
}

New-Item -ItemType Directory -Force -Path $uiModelsDir | Out-Null

# Step 2: Query kernel metadata (integer version number & last run UTC timestamp).
$remoteVersion = $null
$lastRunUtc = $null
try {
    $pullUri = "https://www.kaggle.com/api/v1/kernels/pull?userName=$([Uri]::EscapeDataString($UserName))&kernelSlug=$([Uri]::EscapeDataString($KernelSlug))"
    $pullResp = Invoke-RestMethod -Uri $pullUri -Headers $headers -Method Get -TimeoutSec 30
    if ($pullResp.metadata) {
        if ($null -ne $pullResp.metadata.currentVersionNumber) {
            $remoteVersion = [int]$pullResp.metadata.currentVersionNumber
        } elseif ($null -ne $pullResp.metadata.versionNumber) {
            $remoteVersion = [int]$pullResp.metadata.versionNumber
        }

        foreach ($dateProp in @("lastRunTime", "dateModified", "dateCreated")) {
            if ($pullResp.metadata.PSObject.Properties[$dateProp] -and $pullResp.metadata.$dateProp) {
                $parsed = [DateTimeOffset]::Parse($pullResp.metadata.$dateProp.ToString())
                $lastRunUtc = $parsed.ToUniversalTime().ToString("o")
                break
            }
        }
    }
} catch {
    Write-Warning "[KaggleSync-CI] Could not fetch kernel version metadata: $($_.Exception.Message)"
}

# Step 3: Enumerate all output files across pages from Kaggle's kernels/output endpoint.
$allFiles = New-Object System.Collections.Generic.List[object]
$pageToken = $null
do {
    $listUri = "https://www.kaggle.com/api/v1/kernels/output?userName=$([Uri]::EscapeDataString($UserName))&kernelSlug=$([Uri]::EscapeDataString($KernelSlug))"
    if ($pageToken) {
        $listUri += "&pageToken=$([Uri]::EscapeDataString($pageToken))"
    }

    $resp = Invoke-RestMethod -Uri $listUri -Headers $headers -Method Get -TimeoutSec 30
    if ($resp.files) {
        foreach ($f in $resp.files) {
            $allFiles.Add($f)
        }
    }
    $pageToken = if ($resp.PSObject.Properties["nextPageToken"]) { $resp.nextPageToken } else { $null }
} while ($pageToken)

Write-Host "[KaggleSync-CI] Found $($allFiles.Count) output file(s) on $UserName/$KernelSlug (version: $(if ($null -ne $remoteVersion) { "v$remoteVersion" } else { 'unknown' }))."

# Step 4: Match and atomically download required ONNX models, optional Tier 2 crop model, and eval JSON reports.
$targets = $requiredModels + $optionalModels + $optionalReports
$downloadedNames = New-Object System.Collections.Generic.List[string]

foreach ($targetName in $targets) {
    $match = $allFiles | Where-Object {
        $_.fileName -and ([System.IO.Path]::GetFileName($_.fileName) -ieq $targetName)
    } | Select-Object -First 1

    if (-not $match) {
        if ($requiredModels -contains $targetName) {
            throw "[KaggleSync-CI] Required model '$targetName' was not found in $UserName/$KernelSlug outputs."
        }
        continue
    }

    $destPath = Join-Path $uiModelsDir $targetName
    $tmpPath = "$destPath.download.tmp"
    $dlUrl = if ($match.PSObject.Properties["url"] -and $match.url) {
        $match.url
    } else {
        "https://www.kaggle.com/api/v1/kernels/output/download?userName=$([Uri]::EscapeDataString($UserName))&kernelSlug=$([Uri]::EscapeDataString($KernelSlug))&fileName=$([Uri]::EscapeDataString($match.fileName))"
    }

    Write-Host "[KaggleSync-CI] Downloading $targetName..."
    $wc = New-Object System.Net.WebClient
    try {
        # Only attach Kaggle Authorization to *kaggle.com (pre-signed GCS URLs reject extra auth headers).
        if (([Uri]$dlUrl).Host -like "*kaggle.com") {
            $wc.Headers.Add("Authorization", $headers["Authorization"])
        }
        $wc.DownloadFile($dlUrl, $tmpPath)
    } finally {
        $wc.Dispose()
    }

    if ((Get-Item -LiteralPath $tmpPath).Length -le 0) {
        Remove-Item -LiteralPath $tmpPath -Force -ErrorAction SilentlyContinue
        throw "[KaggleSync-CI] Downloaded file '$targetName' was empty."
    }

    Move-Item -LiteralPath $tmpPath -Destination $destPath -Force
    $downloadedNames.Add($targetName)
}

# Step 5: Write models_metadata.json consumed by generate-version.ps1 (for xx) and ModelInfoDialog.
$metadata = [ordered]@{
    source        = "kaggle"
    kernel        = "$UserName/$KernelSlug"
    version       = $remoteVersion
    trainedAtUtc  = $lastRunUtc
    syncedAtUtc   = (Get-Date).ToUniversalTime().ToString("o")
    models        = @($downloadedNames | Where-Object { $_ -like "*.onnx" })
    reports       = @($downloadedNames | Where-Object { $_ -like "*.json" })
}
$metadataPath = Join-Path $uiModelsDir "models_metadata.json"
$metadata | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $metadataPath -Encoding UTF8
Write-Host "[KaggleSync-CI] Synced $($downloadedNames.Count) artifact(s) and wrote models_metadata.json (AI v$remoteVersion)." -ForegroundColor Green
