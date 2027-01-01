<#
.SYNOPSIS
    Automatically computes DentalAI's xx.yy.zzzz version number and generates a compiled bilingual C#
    release manifest + changelog (`AppReleaseManifest.g.cs`) at build time.

.DESCRIPTION
    Invoked automatically by `dentalAI.UI/Directory.Build.targets` before compiling `SharedUI`:

      - `xx` (AI model version): Read automatically from `WebUI/wwwroot/models/models_metadata.json`
        (`version` property synced from Kaggle), floored at `version.json` -> `defaultAiVersion`.
        During real builds (`-IncrementBuild`), whenever a strictly higher `xx` is encountered,
        `version.json` -> `defaultAiVersion` is automatically ratcheted up to match.
      - `yy` (UI feature version): Starts from `version.json` -> `uiVersion` and automatically adds
        the count of new UI feature milestones committed in Git after `uiFeatureBaselineCommit`
        (new `.razor` components/pages, `feat:` commits, or merged UI feature PRs).
      - `zzzz` (Build number): Monotonically incremented on every real build (stored in the
        gitignored `SharedUI/obj/dentalai-build-number.txt` file and seeded from the Git commit
        count so clean checkouts remain monotonic). Design-time IDE builds preserve the current
        counter without burning build numbers.

    Builds a clean, user-friendly bilingual (EN/FR) changelog combining:
      1. Live AI model highlights synthesized directly from synced evaluation reports
         (`models_metadata.json`, `fdi_eval_report.json`, `disease_crop_eval_report.json`,
         `disease_eval_report.json`).
      2. Explanatory milestone descriptions from `release-notes.json`.
      3. Any newer Git commits landed after `release-notes.json` -> `curatedThroughCommit`, with
         all maintenance/chore/doc/bugfix commits collapsed into a single clean generic
         "Bug Fixes & Code Quality" entry rather than raw commit noise.

    Writes:
      - `com.maddentist.dentalAI.SharedUI/obj/Generated/AppReleaseManifest.g.cs`
      - `com.maddentist.dentalAI.SharedUI/obj/Generated/AppVersion.g.txt`

.PARAMETER IncrementBuild
    When specified (normal builds), increments the build counter (`zzzz`). Omit during Visual
    Studio design-time builds so IntelliSense passes do not spin build numbers.

.PARAMETER OutputDir
    Target directory for generated artifacts. Defaults to
    `com.maddentist.dentalAI.SharedUI/obj/Generated`.
#>
[CmdletBinding()]
param(
    [switch]$IncrementBuild,
    [string]$OutputDir = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# ---------------------------------------------------------------------------
# Helper Functions
# ---------------------------------------------------------------------------

<#
.SYNOPSIS
    Escapes a string literal safely for double-quoted C# source code.
#>
function ConvertTo-CSharpLiteral {
    param([AllowEmptyString()][string]$Value)
    if ($null -eq $Value) { return '""' }
    $escaped = $Value.Replace('\', '\\').Replace('"', '\"').Replace("`r", "").Replace("`n", "\n")
    return '"' + $escaped + '"'
}

<#
.SYNOPSIS
    Runs a Git command in the given repository and returns stdout lines, or an empty array on failure.
#>
function Invoke-GitSafe {
    param(
        [string]$RepoPath,
        [string[]]$GitArgs
    )
    try {
        $oldPref = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        $output = & git -C $RepoPath @GitArgs 2>$null
        $code = $LASTEXITCODE
        $ErrorActionPreference = $oldPref
        if ($code -ne 0 -or $null -eq $output) {
            return @()
        }
        return @($output)
    }
    catch {
        return @()
    }
}

<#
.SYNOPSIS
    Reads a UTF-8 JSON file reliably under Windows PowerShell 5.1 (which defaults to ANSI without BOM).
#>
function Read-Utf8Json {
    param([string]$Path)
    $raw = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    return $raw | ConvertFrom-Json
}

<#
.SYNOPSIS
    Normalizes a raw Git commit subject into a clean, readable sentence when no curated note exists yet.
#>
function Format-CommitSummary {
    param([string]$Subject)
    if ([string]::IsNullOrWhiteSpace($Subject)) { return "" }

    $clean = $Subject.Trim()
    $clean = [regex]::Replace($clean, '^(feat|fix|chore|docs|refactor|perf|test|style|build|ci)(\([^)]+\))?:\s*', '', 'IgnoreCase')
    $clean = $clean.Trim()
    if ($clean.Length -eq 0) { return "" }

    $formatted = $clean.Substring(0, 1).ToUpperInvariant() + $clean.Substring(1)
    if (-not $formatted.EndsWith(".")) {
        $formatted += "."
    }
    return $formatted
}

<#
.SYNOPSIS
    Classifies a post-baseline Git commit into Ai, Ui, or Maintenance.
#>
function Get-CommitCategory {
    param(
        [string]$Subject,
        [string[]]$ChangedFiles
    )
    $lower = $Subject.ToLowerInvariant()
    $joinedPaths = ($ChangedFiles -join "`n").ToLowerInvariant()

    if ($lower -match '\b(readme|publish|code quality|commenting|refactor|test|gitignore|license|notice|fix|bug|typo|cleanup|chore|docs)\b' -and
        $lower -notmatch '\b(warning|attribution|dialog|ui feature|what.?s new|versioning)\b') {
        return "Maintenance"
    }

    if ($lower -match '\b(ui|dialog|editor|browser|theme|fullscreen|globalization|warning|attribution|what.?s new|version|winui|wrap|icon|notice|model evaluation info)\b' -and
        $lower -notmatch '\b(ai update|tier\s*[123]|stage\s*1\s*ai|model update|grad-cam)\b') {
        return "Ui"
    }

    if ($lower -match '\b(ai|tier\s*[123]|model|onnx|kaggle|grad-cam|fdi|yolo|pathology|contour|absent)\b' -or
        $joinedPaths -match '\.onnx$' -or
        $joinedPaths -match 'dentalinferenceservice\.cs' -or
        $joinedPaths -match 'tootharchcorrector\.cs' -or
        $joinedPaths -match 'yolointerop\.js') {
        return "Ai"
    }

    if ($joinedPaths -match '\.razor' -or
        $joinedPaths -match 'resources/strings' -or
        $joinedPaths -match 'wwwroot/css/') {
        return "Ui"
    }

    return "Maintenance"
}

<#
.SYNOPSIS
    Writes UTF-8 (no BOM) text atomically via a unique temp file to tolerate concurrent MSBuild reads.
#>
function Write-FileIfChangedAtomic {
    param(
        [string]$Path,
        [string]$Content
    )
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }

    if (Test-Path -LiteralPath $Path) {
        $existing = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
        if ($existing -eq $Content) {
            return
        }
    }

    $tmpPath = "$Path.$([Guid]::NewGuid().ToString('N')).tmp"
    [System.IO.File]::WriteAllText($tmpPath, $Content, (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmpPath -Destination $Path -Force
}

# ---------------------------------------------------------------------------
# Step 1: Resolve Paths & Read version.json + models_metadata.json
# ---------------------------------------------------------------------------
$repoRoot = $PSScriptRoot
$sharedObjDir = Join-Path $repoRoot "com.maddentist.dentalAI.SharedUI\obj"
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $sharedObjDir "Generated"
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

$versionJsonPath = Join-Path $repoRoot "version.json"
$releaseNotesPath = Join-Path $repoRoot "release-notes.json"
$modelsDir = Join-Path $repoRoot "com.maddentist.dentalAI.WebUI\wwwroot\models"
$modelsMetaPath = Join-Path $modelsDir "models_metadata.json"
$buildCounterPath = Join-Path $sharedObjDir "dentalai-build-number.txt"

$defaultAiVersion = 1
$baseUiVersion = 1
$uiBaselineCommit = ""

if (Test-Path -LiteralPath $versionJsonPath) {
    $vCfg = Read-Utf8Json -Path $versionJsonPath
    if ($null -ne $vCfg.PSObject.Properties['defaultAiVersion'] -and $null -ne $vCfg.defaultAiVersion) { $defaultAiVersion = [int]$vCfg.defaultAiVersion }
    if ($null -ne $vCfg.PSObject.Properties['uiVersion'] -and $null -ne $vCfg.uiVersion) { $baseUiVersion = [int]$vCfg.uiVersion }
    if ($null -ne $vCfg.PSObject.Properties['uiFeatureBaselineCommit'] -and $null -ne $vCfg.uiFeatureBaselineCommit) { $uiBaselineCommit = [string]$vCfg.uiFeatureBaselineCommit }
}

# Compute `xx` (AI model version) automatically from Kaggle's synced models_metadata.json,
# floored at version.json -> defaultAiVersion so stale metadata never regresses the version.
$aiVersion = $defaultAiVersion
$modelsMeta = $null
if (Test-Path -LiteralPath $modelsMetaPath) {
    try {
        $modelsMeta = Read-Utf8Json -Path $modelsMetaPath
        if ($null -ne $modelsMeta.PSObject.Properties['version'] -and $null -ne $modelsMeta.version -and [int]$modelsMeta.version -gt 0) {
            $metaAiVersion = [int]$modelsMeta.version
            $aiVersion = [Math]::Max($defaultAiVersion, $metaAiVersion)
        }
    }
    catch {
        $modelsMeta = $null
    }
}

# Ratchet version.json -> defaultAiVersion upward whenever a real build sees a newer AI model.
if ($IncrementBuild -and $aiVersion -gt $defaultAiVersion -and (Test-Path -LiteralPath $versionJsonPath)) {
    try {
        $rawVersionJson = [System.IO.File]::ReadAllText($versionJsonPath, [System.Text.Encoding]::UTF8)
        $updatedVersionJson = [regex]::Replace(
            $rawVersionJson,
            '("defaultAiVersion"\s*:\s*)\d+',
            "`${1}$aiVersion",
            1
        )
        if ($updatedVersionJson -ne $rawVersionJson) {
            Write-FileIfChangedAtomic -Path $versionJsonPath -Content $updatedVersionJson
            $defaultAiVersion = $aiVersion
            Write-Host "[DentalAI Version] Ratcheted version.json defaultAiVersion to $aiVersion"
        }
    }
    catch {
        Write-Warning "[DentalAI Version] Could not update defaultAiVersion in version.json: $($_.Exception.Message)"
    }
}

# ---------------------------------------------------------------------------
# Step 2: Compute `yy` (UI Feature Version) & `zzzz` (Build Number)
# ---------------------------------------------------------------------------
$gitCommitCount = 0
$gitHeadShort = ""
$countLines = @(Invoke-GitSafe -RepoPath $repoRoot -GitArgs @("rev-list", "--count", "HEAD"))
if ($countLines.Count -gt 0 -and ($countLines[0] -match '^\d+$')) {
    $gitCommitCount = [int]$countLines[0]
}
$headLines = @(Invoke-GitSafe -RepoPath $repoRoot -GitArgs @("rev-parse", "--short", "HEAD"))
if ($headLines.Count -gt 0) {
    $gitHeadShort = $headLines[0].Trim()
}

# Auto-detect new UI feature milestones committed since uiFeatureBaselineCommit.
$autoUiFeatureDelta = 0
if (-not [string]::IsNullOrWhiteSpace($uiBaselineCommit)) {
    $range = "$uiBaselineCommit..HEAD"
    $featureCommits = New-Object System.Collections.Generic.HashSet[string]

    # (a) Commits that add a brand-new .razor UI component or page under SharedUI.
    $addedRazorCommits = @(Invoke-GitSafe -RepoPath $repoRoot -GitArgs @(
        "log", $range, "--diff-filter=A", "--format=%H", "--",
        "com.maddentist.dentalAI.SharedUI/*.razor",
        "com.maddentist.dentalAI.SharedUI/**/*.razor"
    ))
    foreach ($sha in $addedRazorCommits) {
        if (-not [string]::IsNullOrWhiteSpace($sha)) { [void]$featureCommits.Add($sha.Trim()) }
    }

    # (b) Conventional `feat:` commits or merged UI feature PRs (excluding pure AI/codeQuality merges).
    $subjectLines = @(Invoke-GitSafe -RepoPath $repoRoot -GitArgs @("log", $range, "--format=%H|%s"))
    foreach ($line in $subjectLines) {
        $parts = $line -split '\|', 2
        if ($parts.Count -lt 2) { continue }
        $sha = $parts[0].Trim()
        $subj = $parts[1].Trim()
        if ($subj -match '^feat(\([^)]+\))?:' -or
            ($subj -match '^Merge pull request #\d+ from .+/(ui/|feat|feature|editor|globalization|wrapping)' -and
             $subj -notmatch 'AIupdate|codeQuality')) {
            [void]$featureCommits.Add($sha)
        }
    }

    $autoUiFeatureDelta = $featureCommits.Count
}
$uiVersion = [Math]::Max(0, $baseUiVersion + $autoUiFeatureDelta)

# Compute monotonic `zzzz` build number (seeded from Git commit count; increments on real builds).
$storedBuildNumber = 0
if (Test-Path -LiteralPath $buildCounterPath) {
    $rawCounter = (Get-Content -Raw -LiteralPath $buildCounterPath).Trim()
    if ($rawCounter -match '^\d+$') {
        $storedBuildNumber = [int]$rawCounter
    }
}

$baselineBuild = [Math]::Max($gitCommitCount, $storedBuildNumber)
if ($IncrementBuild) {
    $buildNumber = $baselineBuild + 1
    Write-FileIfChangedAtomic -Path $buildCounterPath -Content $buildNumber.ToString([System.Globalization.CultureInfo]::InvariantCulture)
}
else {
    $buildNumber = [Math]::Max(1, $baselineBuild)
}

$aiTwo = $aiVersion.ToString("D2", [System.Globalization.CultureInfo]::InvariantCulture)
$uiTwo = $uiVersion.ToString("D2", [System.Globalization.CultureInfo]::InvariantCulture)
$buildFour = $buildNumber.ToString("D4", [System.Globalization.CultureInfo]::InvariantCulture)
$fullVersion = "$aiTwo.$uiTwo.$buildFour"
$featureVersion = "$aiTwo.$uiTwo"
$assemblyVersion = "$([Math]::Min(65534, $aiVersion)).$([Math]::Min(65534, $uiVersion)).$([Math]::Min(65534, $buildNumber)).0"
$builtAtUtc = [DateTimeOffset]::UtcNow.ToString("O", [System.Globalization.CultureInfo]::InvariantCulture)

# ---------------------------------------------------------------------------
# Step 3: Build Explanatory Bilingual Changelog (Live AI Metrics + Curated Notes + New Git Commits)
# ---------------------------------------------------------------------------
$currentItems = New-Object System.Collections.Generic.List[hashtable]
$previousItems = New-Object System.Collections.Generic.List[hashtable]

# 3a. Synthesize live bilingual AI model summary directly from synced evaluation reports.
$aiSummaryDate = [DateTimeOffset]::UtcNow.ToString("yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture)
if ($null -ne $modelsMeta -and $null -ne $modelsMeta.PSObject.Properties['trainedAtUtc'] -and -not [string]::IsNullOrWhiteSpace([string]$modelsMeta.trainedAtUtc)) {
    try {
        $aiSummaryDate = ([DateTimeOffset]::Parse([string]$modelsMeta.trainedAtUtc)).ToString("yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture)
    }
    catch { }
}

$fdiReportPath = Join-Path $modelsDir "fdi_eval_report.json"
$cropReportPath = Join-Path $modelsDir "disease_crop_eval_report.json"
$disReportPath = Join-Path $modelsDir "disease_eval_report.json"

$fdiPctEn = ""
$fdiPctFr = ""
if (Test-Path -LiteralPath $fdiReportPath) {
    try {
        $fdiRep = Read-Utf8Json -Path $fdiReportPath
        if ($null -ne $fdiRep.PSObject.Properties['box'] -and $null -ne $fdiRep.box -and $null -ne $fdiRep.box.PSObject.Properties['map50'] -and $null -ne $fdiRep.box.map50) {
            $pctVal = [Math]::Round([double]$fdiRep.box.map50 * 100.0, 1)
            $fdiPctEn = $pctVal.ToString("0.0", [System.Globalization.CultureInfo]::InvariantCulture)
            $fdiPctFr = $fdiPctEn.Replace('.', ',')
        }
    }
    catch { }
}

$disPctEn = ""
$disPctFr = ""
$isCropMode = $false
$isFdiConditioned = $false
$activeDisPath = if (Test-Path -LiteralPath $cropReportPath) { $cropReportPath } elseif (Test-Path -LiteralPath $disReportPath) { $disReportPath } else { $null }
if ($null -ne $activeDisPath) {
    try {
        $disRep = Read-Utf8Json -Path $activeDisPath
        if ($null -ne $disRep.PSObject.Properties['box'] -and $null -ne $disRep.box -and $null -ne $disRep.box.PSObject.Properties['map50'] -and $null -ne $disRep.box.map50) {
            $pctVal = [Math]::Round([double]$disRep.box.map50 * 100.0, 1)
            $disPctEn = $pctVal.ToString("0.0", [System.Globalization.CultureInfo]::InvariantCulture)
            $disPctFr = $disPctEn.Replace('.', ',')
            $isCropMode = ($activeDisPath -eq $cropReportPath)
            if ($null -ne $disRep.PSObject.Properties['fdi_conditioned'] -and $null -ne $disRep.fdi_conditioned -and [bool]$disRep.fdi_conditioned) {
                $isFdiConditioned = $true
            }
        }
    }
    catch { }
}

if (-not [string]::IsNullOrEmpty($fdiPctEn) -and -not [string]::IsNullOrEmpty($disPctEn)) {
    $pipelineEn = if ($isCropMode -and $isFdiConditioned) {
        "two-stage native-resolution tooth crops, CLAHE contrast enhancement, FDI tooth-position conditioning, and Grad-CAM lesion heatmaps"
    } elseif ($isCropMode) {
        "two-stage native-resolution tooth crops with CLAHE contrast enhancement"
    } else {
        "panoramic YOLO11-seg pathology segmentation"
    }
    $pipelineFr = if ($isCropMode -and $isFdiConditioned) {
        "l'analyse en deux $([char]0x00E9)tapes sur recadrages haute r$([char]0x00E9)solution, le contraste CLAHE, le conditionnement FDI et les cartes de chaleur Grad-CAM"
    } elseif ($isCropMode) {
        "l'analyse en deux $([char]0x00E9)tapes sur recadrages haute r$([char]0x00E9)solution avec contraste CLAHE"
    } else {
        "la segmentation panoramique YOLO11-seg des pathologies"
    }

    $aiSummaryEn = "Synced Kaggle model bundle v$aiVersion achieving ${fdiPctEn}% FDI tooth identification (mAP50) and ${disPctEn}% pathology detection (AP50) using $pipelineEn."
    $aiSummaryFr = "Pack de mod$([char]0x00E8)les Kaggle v$aiVersion synchronis$([char]0x00E9) atteignant ${fdiPctFr} % en identification dentaire FDI (mAP50) et ${disPctFr} % en d$([char]0x00E9)tection pathologique (AP50) gr$([char]0x00E2)ce $([char]0x00E0) $pipelineFr."
}
else {
    $aiSummaryEn = "Synced Kaggle ONNX model bundle v$aiVersion for client-side panoramic FDI tooth segmentation and pathology analysis."
    $aiSummaryFr = "Pack de mod$([char]0x00E8)les ONNX Kaggle v$aiVersion synchronis$([char]0x00E9) pour la segmentation panoramique FDI et l'analyse pathologique en local."
}

$currentItems.Add(@{
    Category = "Ai"
    TitleEn = "AI Model Bundle v$aiVersion"
    TitleFr = "Pack de mod$([char]0x00E8)les IA v$aiVersion"
    SummaryEn = $aiSummaryEn
    SummaryFr = $aiSummaryFr
    Date = $aiSummaryDate
})

# 3b. Determine the latest curated commit automatically from Git history of release-notes.json
# so any commit that already updated release-notes.json never leaks raw untranslated commit subjects.
$curatedThroughCommit = ""
$releaseNotes = $null
if (Test-Path -LiteralPath $releaseNotesPath) {
    $releaseNotes = Read-Utf8Json -Path $releaseNotesPath
    $lastNotesCommitLines = @(Invoke-GitSafe -RepoPath $repoRoot -GitArgs @("log", "-n", "1", "--format=%H", "--", "release-notes.json"))
    if ($lastNotesCommitLines.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace($lastNotesCommitLines[0])) {
        $curatedThroughCommit = $lastNotesCommitLines[0].Trim()
    }
    elseif ($null -ne $releaseNotes.PSObject.Properties['curatedThroughCommit'] -and $null -ne $releaseNotes.curatedThroughCommit) {
        $curatedThroughCommit = [string]$releaseNotes.curatedThroughCommit
    }
}

$hasPostCuratedMaintenance = $false
$latestPostMaintDate = [DateTimeOffset]::UtcNow.ToString("yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture)
$seenPostSummaries = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)

if (-not [string]::IsNullOrWhiteSpace($curatedThroughCommit)) {
    $newCommitLines = @(Invoke-GitSafe -RepoPath $repoRoot -GitArgs @(
        "log", "$curatedThroughCommit..HEAD", "--no-merges", "--format=%H|%ad|%s", "--date=short", "-n", "25"
    ))
    foreach ($line in $newCommitLines) {
        $parts = $line -split '\|', 3
        if ($parts.Count -lt 3) { continue }
        $sha = $parts[0].Trim()
        $dateStr = $parts[1].Trim()
        $rawSubj = $parts[2].Trim()

        if ($rawSubj -match '^(Merge |WIP\b|Initial commit$)') { continue }
        $changedFiles = @(Invoke-GitSafe -RepoPath $repoRoot -GitArgs @("diff-tree", "--no-commit-id", "--name-only", "-r", $sha))
        $cat = Get-CommitCategory -Subject $rawSubj -ChangedFiles $changedFiles

        if ($cat -eq "Maintenance") {
            if (-not $hasPostCuratedMaintenance) {
                $latestPostMaintDate = $dateStr
                $hasPostCuratedMaintenance = $true
            }
            continue
        }

        $summary = Format-CommitSummary -Subject $rawSubj
        if ([string]::IsNullOrWhiteSpace($summary)) { continue }
        if (-not $seenPostSummaries.Add($summary)) { continue }

        $currentItems.Add(@{
            Category = $cat
            TitleEn = ""
            TitleFr = ""
            SummaryEn = $summary
            SummaryFr = $summary
            Date = $dateStr
        })
    }
}

# 3c. Load curated bilingual highlights and earlier milestones from release-notes.json.
$curatedHasCurrentMaintenance = $false
if ($null -ne $releaseNotes) {
    if ($null -ne $releaseNotes.PSObject.Properties['currentHighlights'] -and $null -ne $releaseNotes.currentHighlights) {
        foreach ($note in @($releaseNotes.currentHighlights)) {
            $cat = [string]$note.category
            if ($cat -eq "Maintenance") { $curatedHasCurrentMaintenance = $true }
            $currentItems.Add(@{
                Category = $cat
                TitleEn = [string]$note.titleEn
                TitleFr = [string]$note.titleFr
                SummaryEn = [string]$note.summaryEn
                SummaryFr = [string]$note.summaryFr
                Date = [string]$note.date
            })
        }
    }

    if ($null -ne $releaseNotes.PSObject.Properties['earlierMilestones'] -and $null -ne $releaseNotes.earlierMilestones) {
        foreach ($note in @($releaseNotes.earlierMilestones)) {
            $previousItems.Add(@{
                Category = [string]$note.category
                TitleEn = [string]$note.titleEn
                TitleFr = [string]$note.titleFr
                SummaryEn = [string]$note.summaryEn
                SummaryFr = [string]$note.summaryFr
                Date = [string]$note.date
            })
        }
    }
}

# If new maintenance commits landed after curated notes and no maintenance item is already in currentItems, add one generic line.
if ($hasPostCuratedMaintenance -and -not $curatedHasCurrentMaintenance) {
    $currentItems.Add(@{
        Category = "Maintenance"
        TitleEn = "Bug Fixes & Code Quality"
        TitleFr = "Corrections de bugs & qualit$([char]0x00E9) du code"
        SummaryEn = "Bug fixes, code quality improvements, and general maintenance."
        SummaryFr = "Corrections de bugs, am$([char]0x00E9)lioration de la qualit$([char]0x00E9) du code et maintenance g$([char]0x00E9)n$([char]0x00E9)rale."
        Date = $latestPostMaintDate
    })
}

# ---------------------------------------------------------------------------
# Step 4: Emit Generated C# Release Manifest (`AppReleaseManifest.g.cs`)
# ---------------------------------------------------------------------------
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("// <auto-generated />")
[void]$sb.AppendLine("// Generated automatically at build time by dentalAI.UI/generate-version.ps1.")
[void]$sb.AppendLine("#nullable enable")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("using com.maddentist.dentalAI.SharedUI.Models;")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("namespace com.maddentist.dentalAI.SharedUI.Generated;")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("/// <summary>")
[void]$sb.AppendLine("/// Build-time generated version metadata (<c>xx.yy.zzzz</c>) and bilingual changelog")
[void]$sb.AppendLine("/// derived from synced AI model evaluation reports, <c>release-notes.json</c>, and Git history.")
[void]$sb.AppendLine("/// </summary>")
[void]$sb.AppendLine("public static class AppReleaseManifest")
[void]$sb.AppendLine("{")
[void]$sb.AppendLine("    /// <summary>Structured version metadata for the running DentalAI build.</summary>")
[void]$sb.AppendLine("    public static AppVersionInfo CurrentVersion { get; } = new(")
[void]$sb.AppendLine("        AiVersion: $aiVersion,")
[void]$sb.AppendLine("        UiVersion: $uiVersion,")
[void]$sb.AppendLine("        BuildNumber: $buildNumber,")
[void]$sb.AppendLine("        BuiltAtUtc: $(ConvertTo-CSharpLiteral $builtAtUtc),")
[void]$sb.AppendLine("        GitCommitShort: $(ConvertTo-CSharpLiteral $gitHeadShort));")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("    /// <summary>Ordered release groups shown inside the What's New dialog (newest first).</summary>")
[void]$sb.AppendLine("    public static IReadOnlyList<ChangelogRelease> Releases { get; } =")
[void]$sb.AppendLine("    [")

function Append-ReleaseBlock {
    param(
        [System.Text.StringBuilder]$Builder,
        [string]$VersionLabel,
        [bool]$IsCurrent,
        [System.Collections.Generic.List[hashtable]]$Items,
        [bool]$HasTrailingComma
    )
    $releaseDate = if ($Items.Count -gt 0) { $Items[0].Date } else { [DateTimeOffset]::UtcNow.ToString("yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture) }
    $isCurrentLit = if ($IsCurrent) { "true" } else { "false" }

    [void]$Builder.AppendLine("        new(")
    [void]$Builder.AppendLine("            VersionLabel: $(ConvertTo-CSharpLiteral $VersionLabel),")
    [void]$Builder.AppendLine("            ReleaseDate: $(ConvertTo-CSharpLiteral $releaseDate),")
    [void]$Builder.AppendLine("            IsCurrentRelease: $isCurrentLit,")
    [void]$Builder.AppendLine("            Items:")
    [void]$Builder.AppendLine("            [")
    for ($i = 0; $i -lt $Items.Count; $i++) {
        $it = $Items[$i]
        $comma = if ($i -lt ($Items.Count - 1)) { "," } else { "" }
        [void]$Builder.AppendLine(
            "                new(ChangelogCategory.$($it.Category), $(ConvertTo-CSharpLiteral $it.TitleEn), $(ConvertTo-CSharpLiteral $it.TitleFr), $(ConvertTo-CSharpLiteral $it.SummaryEn), $(ConvertTo-CSharpLiteral $it.SummaryFr), $(ConvertTo-CSharpLiteral $it.Date))$comma"
        )
    }
    $endComma = if ($HasTrailingComma) { "," } else { "" }
    [void]$Builder.AppendLine("            ])$endComma")
}

$hasPrevious = $previousItems.Count -gt 0
Append-ReleaseBlock -Builder $sb -VersionLabel $featureVersion -IsCurrent:$true -Items $currentItems -HasTrailingComma:$hasPrevious
if ($hasPrevious) {
    Append-ReleaseBlock -Builder $sb -VersionLabel "History" -IsCurrent:$false -Items $previousItems -HasTrailingComma:$false
}

[void]$sb.AppendLine("    ];")
[void]$sb.AppendLine("}")

$generatedCsPath = Join-Path $OutputDir "AppReleaseManifest.g.cs"
Write-FileIfChangedAtomic -Path $generatedCsPath -Content $sb.ToString()

# Emit a lightweight plain-text version manifest for MSBuild AssemblyVersion/InformationalVersion targets.
$versionLines = @(
    $fullVersion,
    $assemblyVersion,
    $featureVersion,
    $buildNumber.ToString([System.Globalization.CultureInfo]::InvariantCulture)
) -join "`n"
$generatedVerPath = Join-Path $OutputDir "AppVersion.g.txt"
Write-FileIfChangedAtomic -Path $generatedVerPath -Content $versionLines

Write-Host "[DentalAI Version] v$fullVersion (AI=$aiTwo, UI=$uiTwo, Build=$buildFour, Notes=$($currentItems.Count + $previousItems.Count))"
