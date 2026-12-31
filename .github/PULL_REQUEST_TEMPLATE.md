## Summary
<!-- Describe what this PR changes and why. -->

Fixes #<!-- optional issue number -->

## Type of Change
- [ ] Bug fix (non-breaking change fixing an issue)
- [ ] New feature (non-breaking change adding functionality)
- [ ] Localization / translation update (`.resx`)
- [ ] Documentation / build / CI improvement

## Verification & Quality Checklist
- [ ] `dotnet test com.maddentist.dentalAI.Tests/com.maddentist.dentalAI.Tests.csproj -p:SyncKaggleModels=false` passes with 0 failures.
- [ ] Builds with **0 errors and 0 warnings** under `-p:AnalysisLevel=latest-recommended`.
- [ ] Pure clinical/geometric/export logic is extracted into `SharedUI/Helpers/` with corresponding xUnit tests.
- [ ] All new/modified C#, Razor, JS, and PowerShell code has comprehensive XML/JSDoc/comment-based documentation and step-by-step inline comments.
- [ ] All user-facing strings are localized in `Strings.resx` and `Strings.fr.resx` (`<Context>_<SimplifiedEnglishOriginal>`, No code generation) with zero hardcoded UI text.
- [ ] Any new Material Symbols icon is added in strict alphabetical order to `offline-assets.json` (no external CDN `<link>`/`<script>` tags added).
- [ ] `README.md`, `NOTICE`, `release-notes.json` (EN/FR), and `version.json` (`uiVersion` if user-facing) are updated as needed.
- [ ] Confirmed **no identifiable patient radiographs (PHI) or credentials** are included.

## Screenshots (if UI changed)
<!-- Attach before/after screenshots using non-identifiable / public sample data only. -->
