# DentalAI — Panoramic FDI & Pathology Segmentation (UI & Inference App)

> [!WARNING]
> **Clinical & Regulatory Disclaimer:** DentalAI is an AI-assisted tool for **informational and research purposes only**. It is **not a certified medical device** (not CE-marked under EU MDR, not FDA cleared/approved) and **must not be used for medical or dental diagnosis where prohibited by law**. All findings must be independently verified by a licensed dental professional.

**DentalAI** is a Material 3 cross-platform **Blazor WebAssembly** and **.NET MAUI / WinUI 3** desktop application for local, privacy-preserving analysis of panoramic dental radiographs (OPG). All neural network inference runs **100% client-side** via ONNX Runtime Web (WebGPU / WebAssembly)—no radiographs ever leave the user's machine.

Companion training & ONNX export repository: **[DentalAI.train (`maddentist/dentalAI`)](https://github.com/maddentist/dentalAI)**

---

## Key Features

### Two-Stage Local AI Inference Pipeline
- **Stage 1 — FDI Tooth Segmentation (`teeth_fdi_seg.onnx`, 32 classes):** Detects and segments all 32 permanent teeth (`11`–`18`, `21`–`28`, `31`–`38`, `41`–`48`) with anatomical arch-order post-processing (`ToothArchCorrector`).
- **Stage 2 — Native-Resolution Tooth-Crop Pathology Classifier (`disease_crop_cls.onnx`, 4 classes):** Inspired by the DENTEX 2023 1st-place two-stage architecture, extracts each detected tooth at native resolution with interproximal/periapical context padding and CLAHE contrast enhancement, then classifies **Impacted**, **Caries**, **Periapical Lesion**, and **Deep Caries** using an EfficientNet-B2 model with **FDI Tooth-Position Conditioning** and **Grad-CAM lesion heatmap** overlays.
- **Fallback Panoramic Pathology Segmentation (`disease_seg.onnx`):** Seamlessly merges panoramic pathology segmentation masks via IoU overlap when tooth-crop weights are not present.

### Material 3 Clinical Workspace
- **Split 4-Quadrant Odontogram:** Upper arch (Q1 / Q2) above the radiograph and lower arch (Q4 / Q3) below, color-coded consistently with the .NET-rendered SVG radiograph overlays (contours, bounding boxes, FDI labels, and Grad-CAM lesion heatmaps).
- **Dark & Light Themes:** Full Material 3 token-driven dark and light color schemes.
- **Dual Host Support & Browser Compatibility Guard:** Run in any modern browser (**Microsoft Edge 113+**, **Google Chrome 113+**, **Mozilla Firefox 115+**, or **Safari / iOS 16.4+**) via **Blazor WebAssembly** (with pre-boot WebAssembly SIMD verification, localized runtime compatibility banners, and a WebAssembly-only 10-second dismissible toast at startup and after each inference linking to the latest offline Windows desktop GitHub Release) or as a frameless native Windows desktop app (**WinUI 3 / .NET MAUI Blazor Hybrid**).
- **Built-in Material 3 Radiograph Browser:** Browse local radiograph folders directly inside the app without exiting fullscreen, with remembered last folder and viewport-lazy thumbnail loading.
- **100% Offline Radiograph PHI Detection & De-identification:** Every loaded panoramic X-ray is automatically scanned locally via vendored **Tesseract.js (EN/FR)** perimeter OCR and pure C# PNG/JPEG metadata inspection. When burned-in patient text or embedded metadata is detected (or on demand via the toolbar **De-identify** button), an interactive Review & Redact dialog lets clinicians temporarily pre-fill the session's Clinical Summary Report with extracted patient info (held strictly in RAM, never saved), toggle or drag-draw redaction boxes, choose **black-box redaction** or **safe outer-margin cropping**, strip 100% of file metadata, and export a clean anonymized PNG (`opg_deidentified_<hash>.png`) from the Share menu for safe AI training datasets. Whenever patient-identifying text or metadata remains unresolved after skipping or partially applying the dialog, a persistent warning banner stays visible above the radiograph (with **Review & redact** and **Dismiss (false positive)** actions) and disables **Editor Mode** until the issue is resolved.
- **Unified Share Menu — Printable / PDF Clinical Summary Sheet, HL7 FHIR R4/R5 JSON & De-identified PNG:** A single Material 3 **Share** dropdown menu in the workspace toolbar keeps the UI uncluttered while providing clinical sharing and training-export workflows:
  - **Clinical Summary Sheet (Print / A4 PDF):** Generates a live-previewed, 2-page light-theme A4 report with **Page 1** pairing optional print-only patient identification (auto-UPPERCASED family name, Pascal-cased first name, date of birth, ID number — never saved), the color-coded 4-quadrant vector SVG odontogram, the annotated panoramic radiograph underneath (plus an optional unobstructed original radiograph directly below it, compactly sized to fit Page 1), and optional clinician notes; and **Page 2** distributing the structured findings table (clockwise odontogram order `18→11 → 21→28 → 38→31 → 41→48` with full localized anatomical tooth names, all 32 teeth or findings/edits only) across the full page height with a 2 cm spacer above the clinical/regulatory disclaimer. Supports system **Print / Save as PDF** and **Copy plain-text summary** everywhere, plus direct native **Save as PDF** and **Windows Share PDF** (`CoreWebView2.PrintToPdfAsync`) on WinUI 3 desktop.
  - **HL7 FHIR R4/R5 JSON Export:** Exports strictly valid HL7 FHIR `Bundle` JSON (verified with 0 errors and 0 warnings on `validator.fhir.org` under **both FHIR R4 4.0.1 and FHIR R5 5.0.0**: de-identified `Patient`, local `Organization`, `Device`, LOINC `24828-6` `DiagnosticReport`, and per-tooth `Observation` resources with official **SNOMED CT** body structure codes for all 32 permanent teeth alongside **ISO 3950** FDI notation, verified **SNOMED CT** findings, XHTML narratives, confidence scores, AI vs. clinician-edited status, and optional 2D contours). The Share dialog explains HL7 FHIR (linking to `hl7.org/fhir/`), previews the JSON payload, and adapts targets to the host (Clipboard everywhere, native Windows Save File & Share on WinUI, and Web Share API on supported browsers).
- **100% Offline Runtime with Build-Time Security Sync:** Vendors **ONNX Runtime Web** (`ort.webgpu.min.js` + WebGPU/WASM binaries, verified via npm SHA-512 integrity) and local **Roboto / Material Symbols Rounded** WOFF2 fonts directly inside `SharedUI/wwwroot/lib/` so both WebAssembly and WinUI 3 run completely air-gapped with zero CDN requests. At build time, `sync-offline-assets.ps1` automatically checks npm for newer security/patch releases on a 24-hour cooldown (offline-safe, or force-refreshable with `-Force`).

### Fullscreen Clinician Editor Mode
- Available in fullscreen mode to review and correct AI findings:
  - Reassign/swap FDI tooth numbers, toggle Present/Absent status, and toggle pathologies.
  - Add undetected teeth or redraw contours via hybrid freehand/polygon tracing with automatic anatomical zoom and per-tooth overlay visibility toggle.
  - Edits persist automatically per radiograph across sessions (**IndexedDB** on WebAssembly, atomic JSON files in `AppDataDirectory\annotations\` on WinUI) with a top-bar **Pending Modifications** badge to review, discard, or reopen modified studies.

### Transparency, Globalization & Licensing
- **Model Information Dialog:** Displays the synced Kaggle training version, training date, mAP50, precision/recall, per-pathology accuracy bars, and most challenging tooth contours from synced evaluation reports.
- **Globalization (EN / FR):** Live runtime language switching backed by `.resx` resource files (`Strings.resx`, `Strings.fr.resx`).
- **Startup Disclaimer, GitHub Contributors & Interactive License Viewer:** Prompts users with the non-diagnostic regulatory notice at launch (with persisted *"Don't show again"* preference), reopenable anytime via the top-bar Info button with live GitHub contributors (crediting the lead author, displaying other contributors strictly by GitHub username, and indicating AI vs. UI contributions via icon badges), clickable SPDX license pills, and direct project/dataset webpage links.
- **Per-User Inno Setup Installer & GitHub Releases Self-Updater (WinUI 3):** `publish-winui.ps1 -Installer` compiles a per-user Inno Setup 6 installer (`DentalAI-Setup-v<xx.yy.zzzz>-<rid>.exe`, requiring zero Administrator/UAC privileges, installing to `%LOCALAPPDATA%\DentalAI`) plus `update-manifest.json` with SHA-256 checksums for GitHub Releases. On WinUI 3, DentalAI silently checks GitHub Releases on startup (100% offline-safe), automatically prompting only when a newer **AI model version (`xx`)** is published, and also provides a manual **Check for updates** button inside the What's New dialog to install any newer release with SHA-256 verification and seamless silent relaunch.
- **Automatic `xx.yy.zzzz` Versioning & What's New Dialog:** Automatically computes `xx` (AI model version from `models_metadata.json`), `yy` (UI feature version from `version.json` + new UI feature milestones in Git), and `zzzz` (monotonic build counter) at build time, stamps compiled binaries, and synthesizes a bilingual changelog. The **What's New** dialog opens automatically on launch only when `xx` or `yy` changes (never on `zzzz`-only rebuilds) and can be reopened anytime via the top-bar What's New button or version pill.

---

## Solution Structure

| Project | Purpose |
| :--- | :--- |
| [`com.maddentist.dentalAI.SharedUI`](com.maddentist.dentalAI.SharedUI/) | Razor Class Library containing 100% of the shared Material 3 UI (`MainLayout`, `Home`, `RadiographBrowserDialog`, `ClinicalSummaryDialog`, `FhirExportDialog`, `ModelInfoDialog`, `WhatsNewDialog`, `AppUpdateDialog`, `AboutNoticeDialog`), pure clinical/geometric/export helpers, `.resx` localizations, ONNX inference orchestration, and shared `wwwroot/` JS/CSS assets. |
| [`com.maddentist.dentalAI.WebUI`](com.maddentist.dentalAI.WebUI/) | Blazor WebAssembly host (`WebFullscreenService`, `WebRadiographBrowserService` via File System Access API + IndexedDB, `WebRadiographAnnotationStore`, `WebAppSettingsService`, `WebShareExportService`, `WebAppUpdateService`, and `wwwroot/models/*.onnx`). |
| [`com.maddentist.dentalAI.WinUI`](com.maddentist.dentalAI.WinUI/) | .NET MAUI / WinUI 3 Windows desktop host (`net11.0-windows10.0.19041.0`) with custom frameless chrome, native `AppWindow` fullscreen, native `System.IO` radiograph browser, `Preferences.Default` settings, native PDF/file share (`CoreWebView2`), GitHub Releases self-updater, and linked `MauiAsset` ONNX models. |
| [`com.maddentist.dentalAI.Tests`](com.maddentist.dentalAI.Tests/) | xUnit test suite covering chart editing, tooth anatomy estimation, arch correction, IoU merging, evaluation interpretation, HL7 FHIR R4/R5 export, clinical summary builder, browser compatibility evaluation, app update comparison, `.resx` key parity, startup notice preferences, copyright formatting, and SPDX license fetching. |
| [`Directory.Build.targets`](Directory.Build.targets) | MSBuild hooks running `sync-offline-assets.ps1` (24-hour cooldown, SHA-512 verified), `sync-kaggle-models.ps1` (5-minute cooldown), and `generate-version.ps1` to keep offline runtime assets, ONNX models, `xx.yy.zzzz` versions, and changelogs up to date automatically at build time. |
| [`offline-assets.json`](offline-assets.json) & [`sync-offline-assets.ps1`](sync-offline-assets.ps1) | Build-time offline asset bundler fetching the latest SHA-512-verified `onnxruntime-web` release from npm and subsetted local WOFF2 fonts into gitignored `SharedUI/wwwroot/lib/` folders for 100% air-gapped clinic use. |
| [`version.json`](version.json), [`release-notes.json`](release-notes.json) & [`generate-version.ps1`](generate-version.ps1) | Automatic build-time `xx.yy.zzzz` version & bilingual changelog generator combining synced AI model evaluation metrics, curated milestone explanations, and consolidated Git maintenance notes into `SharedUI/obj/Generated/AppReleaseManifest.g.cs`. |
| [`publish-winui.ps1`](publish-winui.ps1), [`sync-kaggle-models-ci.ps1`](sync-kaggle-models-ci.ps1), [`installer/DentalAI.iss`](installer/DentalAI.iss) & [`.github/workflows/release-winui.yml`](.github/workflows/release-winui.yml) | One-command local publisher and automated GitHub Actions release pipeline (`master` push, manual/Kaggle dispatch, and a daily `05:00 UTC` lightweight Ubuntu safety-net cron check that only boots the Windows runner when Kaggle has a newer AI model version than the latest GitHub Release) syncing Kaggle models via `KAGGLE_JSON`, stamping identical `xx.yy.zzzz` versions across `win-x64` and `win-arm64` per-user Inno Setup 6 installers, publishing `update-manifest.json`, and keeping at most the 2 latest GitHub Releases. |

---

## Getting Started

### Prerequisites
- **[.NET 11 SDK](https://dotnet.microsoft.com/)**
- For the WinUI 3 desktop host: Windows 10/11 and the **.NET MAUI** workload (`dotnet workload install maui-windows`).
- Trained ONNX models placed in `com.maddentist.dentalAI.WebUI/wwwroot/models/`:
  - `teeth_fdi_seg.onnx` *(required)*
  - **At least one pathology model:**
    - `disease_crop_cls.onnx` *(recommended Tier 2 / 2.5 native-resolution tooth-crop pathology classifier with Grad-CAM)*
    - `disease_seg.onnx` *(panoramic pathology segmentation fallback used when `disease_crop_cls.onnx` is not present)*
  - Optional evaluation manifests: `models_metadata.json`, `fdi_eval_report.json`, `disease_eval_report.json`, `disease_crop_eval_report.json`

> [!TIP]
> If the companion `DentalAI.train` repository is checked out alongside `dentalAI.UI` with a valid `kaggle.json` in the workspace root, building `WebUI` or `WinUI` automatically syncs the latest trained models from Kaggle. Pass `-p:SyncKaggleModels=false` to skip remote syncing.

### Build, Run & Test

```powershell
# Run the full unit test suite (including EN/FR .resx parity checks)
dotnet test com.maddentist.dentalAI.Tests/com.maddentist.dentalAI.Tests.csproj

# Run the Blazor WebAssembly app locally
dotnet run --project com.maddentist.dentalAI.WebUI/com.maddentist.dentalAI.WebUI.csproj -p:SyncKaggleModels=false

# Build the WinUI 3 Windows desktop app
dotnet build com.maddentist.dentalAI.WinUI/com.maddentist.dentalAI.WinUI.csproj -p:SyncKaggleModels=false

# Check for newer ONNX Runtime Web security/patch updates without modifying local files
.\sync-offline-assets.ps1 -CheckOnly

# Force-refresh vendored ONNX Runtime Web (SHA-512 verified) and local WOFF2 fonts
.\sync-offline-assets.ps1 -Force

# Publish a standalone, 100% offline self-contained WinUI 3 folder or per-user Inno Setup installer
.\publish-winui.ps1                                        # Auto-detects host architecture (win-arm64 / win-x64)
.\publish-winui.ps1 -Runtime win-x64 -Zip                  # Intel/AMD Windows PCs -> publish\DentalAI-win-x64.zip
.\publish-winui.ps1 -Runtime both -Installer               # Per-user Inno Setup .exe installers + update-manifest.json for GitHub Releases
.\publish-winui.ps1 -Runtime win-x64 -ForceUpdateOfflineAssets -Zip  # Force security refresh before publishing
.\publish-winui.ps1 -Runtime both -Zip                     # Both architectures

# Run strict Roslyn static analysis check (0 warnings expected)
dotnet build com.maddentist.dentalAI.SharedUI/com.maddentist.dentalAI.SharedUI.csproj -p:AnalysisLevel=latest-recommended
```

> [!NOTE]
> Because `com.maddentist.dentalAI.WinUI` uses `<WindowsPackageType>None</WindowsPackageType>` (unpackaged `.exe` distribution so teammates can run DentalAI without installing a code-signing certificate), Visual Studio's graphical **Publish** menu is disabled. Use [`publish-winui.ps1`](publish-winui.ps1) to generate self-contained folders, `.zip` archives, or per-user Inno Setup 6 `.exe` installers (`-Installer`, which also writes `update-manifest.json`) with the Windows App SDK runtime, ONNX models, `LICENSE`, and `NOTICE` bundled automatically.

### Local Debug Flags (`debug.local.json`)
In **Debug** builds of `com.maddentist.dentalAI.WinUI`, you can optionally enable developer testing toggles without modifying environment variables or rebuilding:
1. Copy [`com.maddentist.dentalAI.WinUI/debug.local.example.json`](com.maddentist.dentalAI.WinUI/debug.local.example.json) to `com.maddentist.dentalAI.WinUI/debug.local.json` (gitignored and never included in Release builds or publishes).
2. Set the flags you need — for example:
   ```json
   {
     "forceUpdateCheck": true
   }
   ```
   - `forceUpdateCheck`: Compares the real latest GitHub Release against `v00.00.0000` when checking for updates so you can preview the update dialog, formatted release notes, and live download progress in Debug (also controllable via `DENTALAI_DEBUG_FORCE_UPDATE=1`).
3. If `debug.local.json` is absent or invalid JSON, Debug builds safely fall back to default behavior without crashing.

### Automated GitHub Actions Releases
[`.github/workflows/release-winui.yml`](.github/workflows/release-winui.yml) builds and publishes per-user WinUI 3 installers (`win-x64` + `win-arm64` sharing the exact same `xx.yy.zzzz` version) automatically whenever:
- Code is pushed to `master` (ignoring doc-only edits).
- The Kaggle training notebook's final cell calls `trainer.finalize_and_trigger_release()` (or a maintainer clicks **Run workflow** manually).
- The daily `05:00 UTC` lightweight Ubuntu safety-net cron job detects a newer Kaggle model version than the latest published GitHub Release (`xx`).

To enable Kaggle model syncing in CI, add a repository secret named **`KAGGLE_JSON`** under **Settings → Secrets and variables → Actions** containing the contents of your `kaggle.json` (or your `KGAT_...` API token). Older GitHub Releases and tags are pruned automatically so at most the **2 most recent releases** are retained.

---

## Scientific & Dataset Attributions

- **DENTEX Dataset & Benchmark (`CC BY-NC-SA 4.0`):**
  [Hugging Face — `ibrahimhamamci/DENTEX`](https://huggingface.co/datasets/ibrahimhamamci/DENTEX)
  - Hamamci, I. E., Er, S., Simsar, E., et al., *"DENTEX: An Abnormal Tooth Detection with Dental Enumeration and Diagnosis Benchmark for Panoramic X-rays"*, MICCAI 2023 ([arXiv:2305.19112](https://arxiv.org/abs/2305.19112)).
  - Hamamci, I. E., et al., *"Diffusion-based hierarchical multi-label object detection to analyze panoramic dental x-rays"*, MICCAI 2023, pp. 389–399 (Springer).
- **DENTEX 2023 Challenge 1st-Place Two-Stage Strategy (`sjtu-seiee-426`):**
  - He, L., Liu, Y., & Wang, L., *"Integrated Segmentation and Detection Models for Dentex Challenge 2023"*, Shanghai Jiao Tong University, MICCAI 2023 ([arXiv:2308.14161](https://arxiv.org/abs/2308.14161)).

---

## Contributing

Contributions, bug reports, clinical feedback, translations, and pull requests are welcome! Please read **[CONTRIBUTING.md](CONTRIBUTING.md)** for build/test instructions, `.resx` globalization rules, offline asset guidelines, and strict Roslyn analysis requirements, and use the structured [GitHub Issue Templates](../../issues/new/choose) when opening an issue.

If you find DentalAI useful and would like to help fund development and AI training, you can also support the project on **[Buy Me a Coffee](https://www.buymeacoffee.com/maddentist)**.

---

## Authorship & License

**Copyright © 2026 Mathieu A. Derbanne, DDS, MS, PhD**

- **Source code:** Licensed under the **[Apache License, Version 2.0](LICENSE)**. Redistributions and derivative works must preserve the attribution notices in **[NOTICE](NOTICE)**.
- **Upstream ML model & dataset restrictions:**
  - Bundled or synced model weights trained on **DENTEX** are derived from a **[CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/)** dataset and are strictly restricted to **non-commercial research** unless retrained on commercially licensed or proprietary clinical data.
  - YOLO11 training pipelines rely on **Ultralytics** (**[AGPL-3.0](https://www.gnu.org/licenses/agpl-3.0.en.html)** / Ultralytics Enterprise License).
- See [NOTICE](NOTICE) for the full list of third-party frameworks, libraries, and asset licenses.
