# Contributing to DentalAI (UI & Inference App)

Thank you for your interest in contributing to **DentalAI**! Whether you are fixing a bug, improving clinical UX, adding a new language translation, or strengthening HL7 FHIR / PDF reporting, your help is warmly welcome.

> [!IMPORTANT]
> **Clinical Safety & Privacy:** DentalAI is an informational and research tool (**not** a certified medical device). Never commit, attach, or share identifiable patient radiographs, personal health information (PHI), or API credentials (`kaggle.json`, tokens) in pull requests or issues.

---

## Ways to Contribute

- **Report bugs or clinical UX issues** using our [Issue Templates](../../issues/new/choose).
- **Suggest enhancements** (odontogram usability, PDF clinical sheet, HL7 FHIR interoperability, accessibility).
- **Contribute translations** (improve English/French dental terminology or add a new `.resx` language).
- **Submit Pull Requests** with well-documented, tested code.

> Looking to improve AI training, datasets, or ONNX export? Head to the companion repository: **[DentalAI.train (`maddentist/dentalAI`)](https://github.com/maddentist/dentalAI)**.

---

## Development Setup

### Prerequisites
- **[.NET 11 SDK](https://dotnet.microsoft.com/)**
- *(For WinUI 3 desktop)* Windows 10/11 and the .NET MAUI Windows workload:
  ```powershell
  dotnet workload install maui-windows
  ```
- Trained ONNX models in `com.maddentist.dentalAI.WebUI/wwwroot/models/` (`teeth_fdi_seg.onnx` plus `disease_crop_cls.onnx` and/or `disease_seg.onnx`).

### Fork, Branch & Run
1. **Fork** this repository and clone your fork locally.
2. Create a descriptive branch from `master`:
   ```powershell
   git checkout -b feat/short-description
   ```
3. Run the unit test suite (skipping remote Kaggle sync if you don't have a `kaggle.json`):
   ```powershell
   dotnet test com.maddentist.dentalAI.Tests/com.maddentist.dentalAI.Tests.csproj -p:SyncKaggleModels=false
   ```
4. Launch the Blazor WebAssembly host locally:
   ```powershell
   dotnet run --project com.maddentist.dentalAI.WebUI/com.maddentist.dentalAI.WebUI.csproj -p:SyncKaggleModels=false
   ```

---

## Coding Standards & Project Rules

Please follow these guidelines so pull requests can be reviewed and merged smoothly:

### 1. Strict Static Analysis (0 Errors, 0 Warnings)
All `.NET` projects must build cleanly with zero errors and zero warnings under strict Roslyn analyzers:
```powershell
dotnet build com.maddentist.dentalAI.SharedUI/com.maddentist.dentalAI.SharedUI.csproj -p:AnalysisLevel=latest-recommended -p:SyncKaggleModels=false
dotnet test com.maddentist.dentalAI.Tests/com.maddentist.dentalAI.Tests.csproj -p:AnalysisLevel=latest-recommended -p:SyncKaggleModels=false
```
- Never introduce `async void` event handlers (use `_ = InvokeAsync(...)` with `_disposed` guards).
- Synchronize concurrent file writes (`SemaphoreSlim` + atomic temp-file replacement).
- Implement `IDisposable` / `IAsyncDisposable` cleanly (calling `GC.SuppressFinalize(this)` on non-sealed classes) and reuse IndexedDB connections.

### 2. Comprehensive Documentation
Every new or modified file, type, method, property, field, and non-trivial algorithm step must be documented:
- **C# / Razor:** Full XML doc comments (`/// <summary>`, `<param>`, `<returns>`) plus step-by-step inline comments inside multi-step methods.
- **JavaScript:** File header, JSDoc (`/** ... */`) on all constants, variables, and functions, plus inline step comments.
- **PowerShell:** Comment-based help (`.SYNOPSIS`, `.DESCRIPTION`, `.PARAMETER`) and inline step comments.

### 3. Automated Testing
- Extract pure clinical, geometric, export, or formatting logic into testable helpers under `com.maddentist.dentalAI.SharedUI/Helpers/` rather than bloating Razor components.
- Add or update xUnit tests in `com.maddentist.dentalAI.Tests/` for every logic change and verify `dotnet test` passes 100%.

### 4. Globalization (No Hardcoded UI Strings)
Never hardcode user-facing text in Razor or C#.
- Add/update entries in `com.maddentist.dentalAI.SharedUI/Resources/Strings.resx` (neutral/English) and `Strings.fr.resx` (French, using accurate dental/odontology terminology) and resolve them via `ILocalizationService`.
- **Key naming convention:** `<Context>_<SimplifiedEnglishOriginal>` in PascalCase (e.g., `Home_AnalyzeRadiograph`, `Pathology_PeriapicalLesion`).
- Add `<comment>` elements whenever a resource string contains format placeholders (`{0}`, `{1}`, etc.).
- Keep `.resx` files on **No code generation**. The xUnit suite automatically verifies EN/FR key parity!

### 5. Offline-First Assets & Material Symbols
DentalAI must remain **100% functional offline** with zero external CDN `<link>` or `<script>` tags in `index.html`.
- Whenever adding a new `<span class="material-symbols-rounded">` icon, add its exact icon name in **strict alphabetical order** to `fonts.materialSymbolIcons` in [`offline-assets.json`](offline-assets.json) and run `.\sync-offline-assets.ps1` to refresh the local WOFF2 font subset.
- Never commit generated files inside `SharedUI/wwwroot/lib/onnxruntime-web/` or `SharedUI/wwwroot/lib/fonts/` (they are gitignored and synced at build time).

### 6. Documentation, Legal Notices & Release Notes
When adding user-facing features, architecture changes, or new third-party dependencies:
- Update [`README.md`](README.md), [`NOTICE`](NOTICE), and `SharedUI/Helpers/AttributionCatalog.cs` if third-party libraries/assets changed.
- Add bilingual EN/FR release notes to [`release-notes.json`](release-notes.json) (and bump `uiVersion` in [`version.json`](version.json) for user-facing UI features).

---

## Submitting a Pull Request

1. Keep PRs focused on a single feature, bug fix, or translation update.
2. Target the **`master`** branch.
3. Fill out the Pull Request template completely and verify every checklist item.
4. For UI changes, attach before/after screenshots (using **non-identifiable / public sample data only**).

---

## Contributor Recognition & Licensing

- **Contributor attribution:** Merged contributors appear in DentalAI's in-app **About → Contributors** dialog by their **GitHub username** (preserving real-name anonymity) with a UI contribution badge.
- **License:** By submitting a Pull Request, you agree that your contributions to this repository are licensed under the **[Apache License, Version 2.0](LICENSE)** (preserving [NOTICE](NOTICE)). Note that model weights trained on DENTEX remain subject to DENTEX's non-commercial **CC BY-NC-SA 4.0** terms.
