using System.Globalization;
using System.Net;
using System.Text;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Ephemeral patient identification details optionally entered by the clinician for printing or PDF export.
/// Never persisted to browser storage, local files, or HL7 FHIR payloads.
/// </summary>
/// <param name="FamilyName">Patient family / last name.</param>
/// <param name="FirstName">Patient given / first name.</param>
/// <param name="DateOfBirth">Patient date of birth (e.g., <c>YYYY-MM-DD</c>).</param>
/// <param name="IdentificationNumber">Clinic, hospital, or national patient identifier.</param>
public sealed record PatientIdentification(
    string? FamilyName = null,
    string? FirstName = null,
    string? DateOfBirth = null,
    string? IdentificationNumber = null)
{
    /// <summary>True when at least one identification field contains non-whitespace text.</summary>
    public bool HasAny =>
        !string.IsNullOrWhiteSpace(FamilyName)
        || !string.IsNullOrWhiteSpace(FirstName)
        || !string.IsNullOrWhiteSpace(DateOfBirth)
        || !string.IsNullOrWhiteSpace(IdentificationNumber);
}

/// <summary>
/// Options controlling which sections are included in a generated DentalAI clinical summary sheet.
/// </summary>
/// <param name="IncludeRadiograph">When <c>true</c> and a radiograph snapshot is supplied, embeds the annotated panoramic image below the odontogram on Page 1.</param>
/// <param name="IncludeUnannotatedRadiograph">When <c>true</c> and a radiograph snapshot is supplied, embeds the original unobstructed panoramic radiograph directly underneath the annotated one on Page 1.</param>
/// <param name="IncludeAllTeeth">When <c>true</c>, lists all 32 permanent FDI slots on Page 2; when <c>false</c>, lists only teeth with pathologies or clinician edits.</param>
/// <param name="ClinicianNote">Optional free-text note added for archiving or patient communication.</param>
/// <param name="Patient">Optional ephemeral print-only patient identification (never saved).</param>
public sealed record ClinicalSummaryOptions(
    bool IncludeRadiograph = true,
    bool IncludeUnannotatedRadiograph = false,
    bool IncludeAllTeeth = true,
    string? ClinicianNote = null,
    PatientIdentification? Patient = null);

/// <summary>
/// Snapshot of the analyzed radiograph passed to <see cref="ClinicalSummaryReportBuilder"/>.
/// </summary>
/// <param name="Teeth">Consolidated 32-tooth FDI chart (AI inference plus any Editor Mode modifications).</param>
/// <param name="AppVersion">Running DentalAI <c>xx.yy.zzzz</c> version metadata.</param>
/// <param name="RadiographFileName">Optional source radiograph filename (no patient PII).</param>
/// <param name="ImageHash">Optional SHA-256 hex digest of the radiograph bytes for archiving traceability.</param>
/// <param name="ImageWidth">Natural radiograph width in pixels (used for SVG overlay <c>viewBox</c>).</param>
/// <param name="ImageHeight">Natural radiograph height in pixels (used for SVG overlay <c>viewBox</c>).</param>
/// <param name="RadiographDataUrl">Optional base64 <c>data:image/...</c> snapshot captured from the canvas.</param>
/// <param name="GeneratedAtLocal">Optional local timestamp override (defaults to <see cref="DateTimeOffset.Now"/>).</param>
public sealed record ClinicalSummaryInput(
    IReadOnlyList<ToothResult> Teeth,
    AppVersionInfo AppVersion,
    string? RadiographFileName = null,
    string? ImageHash = null,
    int ImageWidth = 0,
    int ImageHeight = 0,
    string? RadiographDataUrl = null,
    DateTimeOffset? GeneratedAtLocal = null);

/// <summary>
/// Localized UI strings consumed by <see cref="ClinicalSummaryReportBuilder"/> so the pure report
/// builder remains completely decoupled from Blazor DI and fully unit-testable in any culture.
/// </summary>
public sealed record ClinicalSummaryLabels(
    string DocumentTitle,
    string StatusPreliminaryAi,
    string StatusClinicianReviewedFormat,
    string GeneratedAtFormat,
    string SourceFileFormat,
    string RadiographHeading,
    string UnannotatedRadiographHeading,
    string OdontogramHeading,
    string FindingsHeading,
    string NotesHeading,
    string DisclaimerHeading,
    string DisclaimerBody,
    string NoFindingsNote,
    string PresentLabel,
    string SoundLabel,
    string PathologyLabel,
    string AbsentLabel,
    string CariesLabel,
    string DeepCariesLabel,
    string PeriapicalLabel,
    string ImpactedLabel,
    string QuadrantQ1,
    string QuadrantQ2,
    string QuadrantQ3,
    string QuadrantQ4,
    string ColFdi,
    string ColTooth,
    string ColStatus,
    string ColConfidence,
    string OriginAiFormat,
    string OriginClinicianEdited,
    string OriginNotDetected,
    string ManualShortLabel,
    string CopyrightLine,
    string PageTwoDivider,
    string PatientHeading,
    string PatientFamilyNameLabel,
    string PatientFirstNameLabel,
    string PatientDobLabel,
    string PatientIdLabel,
    Func<ToothResult, string> FormatToothStatus,
    Func<string, string> FormatToothName)
{
    /// <summary>
    /// Creates a <see cref="ClinicalSummaryLabels"/> snapshot bound to the active <see cref="ILocalizationService"/>.
    /// </summary>
    /// <param name="l">Active localization service.</param>
    /// <returns>Populated localized label bundle.</returns>
    public static ClinicalSummaryLabels FromLocalization(ILocalizationService l)
    {
        ArgumentNullException.ThrowIfNull(l);

        return new ClinicalSummaryLabels(
            DocumentTitle: l["SummaryReport_DocumentTitle"],
            StatusPreliminaryAi: l["SummaryReport_StatusPreliminaryAi"],
            StatusClinicianReviewedFormat: l["SummaryReport_StatusClinicianReviewed"],
            GeneratedAtFormat: l["SummaryReport_GeneratedAt"],
            SourceFileFormat: l["SummaryReport_SourceFile"],
            RadiographHeading: l["SummaryReport_RadiographHeading"],
            UnannotatedRadiographHeading: l["SummaryReport_UnannotatedRadiographHeading"],
            OdontogramHeading: l["SummaryReport_OdontogramHeading"],
            FindingsHeading: l["SummaryReport_FindingsHeading"],
            NotesHeading: l["SummaryReport_NotesHeading"],
            DisclaimerHeading: l["SummaryReport_DisclaimerHeading"],
            DisclaimerBody: l["About_WarningBody"],
            NoFindingsNote: l["SummaryReport_NoFindingsNote"],
            PresentLabel: l["Summary_Present"],
            SoundLabel: l["Summary_Sound"],
            PathologyLabel: l["Summary_Pathology"],
            AbsentLabel: l["Summary_Absent"],
            CariesLabel: l["Pathology_Caries"],
            DeepCariesLabel: l["Pathology_DeepCaries"],
            PeriapicalLabel: l["Pathology_PeriapicalLesion"],
            ImpactedLabel: l["Pathology_Impacted"],
            QuadrantQ1: l["Quadrant_Q1UpperRight"],
            QuadrantQ2: l["Quadrant_Q2UpperLeft"],
            QuadrantQ3: l["Quadrant_Q3LowerLeft"],
            QuadrantQ4: l["Quadrant_Q4LowerRight"],
            ColFdi: l["SummaryReport_ColFdi"],
            ColTooth: l["SummaryReport_ColTooth"],
            ColStatus: l["SummaryReport_ColStatus"],
            ColConfidence: l["SummaryReport_ColConfidence"],
            OriginAiFormat: l["SummaryReport_OriginAi"],
            OriginClinicianEdited: l["SummaryReport_OriginClinicianEdited"],
            OriginNotDetected: l["SummaryReport_OriginNotDetected"],
            ManualShortLabel: l["Editor_ManualShort"],
            CopyrightLine: l.Format("About_CopyrightLine", CopyrightNotice.FormatYearRange(DateTime.Now.Year)),
            PageTwoDivider: l["SummaryReport_PageTwoDivider"],
            PatientHeading: l["SummaryReport_PatientReportHeading"],
            PatientFamilyNameLabel: l["SummaryReport_PatientFamilyName"],
            PatientFirstNameLabel: l["SummaryReport_PatientFirstName"],
            PatientDobLabel: l["SummaryReport_PatientDob"],
            PatientIdLabel: l["SummaryReport_PatientId"],
            FormatToothStatus: l.GetToothStatusText,
            FormatToothName: l.GetToothName);
    }
}

/// <summary>
/// Pure, zero-dependency generator for DentalAI's printable / PDF Clinical Summary Sheet and
/// plain-text clinical report. Produces self-contained light-theme A4 HTML with inline vector SVG
/// odontogram and annotated radiograph overlays, color-coded findings table, and regulatory disclaimer.
/// </summary>
public static class ClinicalSummaryReportBuilder
{
    /// <summary>Upper-right quadrant (Q1) ordered patient-facing from posterior (18) to midline (11).</summary>
    private static readonly string[] Q1Order = ["18", "17", "16", "15", "14", "13", "12", "11"];

    /// <summary>Upper-left quadrant (Q2) ordered patient-facing from midline (21) to posterior (28).</summary>
    private static readonly string[] Q2Order = ["21", "22", "23", "24", "25", "26", "27", "28"];

    /// <summary>Lower-right quadrant (Q4) ordered patient-facing from posterior (48) to midline (41).</summary>
    private static readonly string[] Q4Order = ["48", "47", "46", "45", "44", "43", "42", "41"];

    /// <summary>Lower-left quadrant (Q3) ordered patient-facing from midline (31) to posterior (38).</summary>
    private static readonly string[] Q3Order = ["31", "32", "33", "34", "35", "36", "37", "38"];

    /// <summary>
    /// Canonical clockwise odontogram reading order for the findings table starting at top-left (18):
    /// Q1 (<c>18..11</c>) → Q2 (<c>21..28</c>) → Q3 (<c>38..31</c>) → Q4 (<c>41..48</c>).
    /// </summary>
    private static readonly Dictionary<string, int> ClockwiseFdiRank = new string[]
    {
        "18", "17", "16", "15", "14", "13", "12", "11",
        "21", "22", "23", "24", "25", "26", "27", "28",
        "38", "37", "36", "35", "34", "33", "32", "31",
        "41", "42", "43", "44", "45", "46", "47", "48"
    }
    .Select((fdi, index) => (fdi, index))
    .ToDictionary(pair => pair.fdi, pair => pair.index, StringComparer.Ordinal);

    /// <summary>
    /// Builds a self-contained HTML fragment (including scoped <c>&lt;style&gt;</c> block) representing
    /// the printable A4 Clinical Summary Sheet. Safe to mount both inside the live preview dialog and
    /// inside <c>#dentalai-print-root</c> for printing / native WebView2 PDF export.
    /// </summary>
    /// <param name="input">Analyzed radiograph and 32-tooth chart snapshot.</param>
    /// <param name="options">Section inclusion options and optional clinician note.</param>
    /// <param name="labels">Localized display labels for all headings, columns, and notices.</param>
    /// <returns>Complete HTML fragment string with all dynamic user text properly HTML-encoded.</returns>
    public static string BuildPrintHtmlFragment(
        ClinicalSummaryInput input,
        ClinicalSummaryOptions options,
        ClinicalSummaryLabels labels)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(labels);

        var timestamp = input.GeneratedAtLocal ?? DateTimeOffset.Now;
        var presentCount = input.Teeth.Count(t => t.IsPresent);
        var soundCount = input.Teeth.Count(t => t.IsPresent && t.IsSound);
        var pathologyCount = input.Teeth.Count(t => t.IsPresent && !t.IsSound);
        var absentCount = input.Teeth.Count(t => !t.IsPresent);
        var modifiedCount = input.Teeth.Count(t => t.IsModified);

        var statusBadgeText = modifiedCount > 0
            ? string.Format(CultureInfo.CurrentCulture, labels.StatusClinicianReviewedFormat, modifiedCount)
            : labels.StatusPreliminaryAi;

        var generatedText = string.Format(
            CultureInfo.CurrentCulture,
            labels.GeneratedAtFormat,
            timestamp.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture));

        var hasSafeSnapshot = !string.IsNullOrWhiteSpace(input.RadiographDataUrl)
            && IsSafeImageDataUrl(input.RadiographDataUrl);
        var showAnnotatedXray = options.IncludeRadiograph && hasSafeSnapshot;
        var showUnannotatedXray = options.IncludeUnannotatedRadiograph && hasSafeSnapshot;
        var isDualXrayLayout = showAnnotatedXray && showUnannotatedXray;
        var hasPatient = options.Patient is { HasAny: true };
        // Target max height per radiograph so Header + optional Patient ID + KPIs + Odontogram + both X-rays fit cleanly on A4 Page 1.
        var xrayMaxHeightPx = isDualXrayLayout ? (hasPatient ? 218 : 235) : 340;

        var sb = new StringBuilder(16384);

        // Step 1: Emit scoped A4 print-ready light-theme stylesheet so dark app themes never bleed in.
        sb.Append(ScopedPrintStyles);
        sb.Append("<article class=\"cs-sheet").Append(isDualXrayLayout ? " cs-dual-xrays" : string.Empty).Append("\">");

        // Page 1 container (Header + KPIs + Odontogram + X-Ray(s) + optional notes).
        sb.Append("<div class=\"cs-page cs-page-one\">");

        // Step 2: Header band with brand mark, title, metadata, and AI/Clinician review status badge.
        sb.Append("<header class=\"cs-header\">");
        sb.Append("<div class=\"cs-brand\">");
        sb.Append(InlineToothLogoSvg);
        sb.Append("<div>");
        sb.Append("<div class=\"cs-brand-row\"><span class=\"cs-brand-name\">DentalAI</span>");
        sb.Append("<span class=\"cs-version-pill\">v").Append(Html(input.AppVersion.FullVersion)).Append("</span></div>");
        sb.Append("<h1 class=\"cs-doc-title\">").Append(Html(labels.DocumentTitle)).Append("</h1>");
        sb.Append("</div></div>");

        sb.Append("<div class=\"cs-meta-col\">");
        sb.Append("<span class=\"cs-status-pill ").Append(modifiedCount > 0 ? "is-reviewed" : "is-ai").Append("\">")
            .Append(Html(statusBadgeText)).Append("</span>");
        sb.Append("<div class=\"cs-meta-line\">").Append(Html(generatedText)).Append("</div>");
        if (!string.IsNullOrWhiteSpace(input.RadiographFileName))
        {
            var studyText = string.Format(CultureInfo.CurrentCulture, labels.SourceFileFormat, input.RadiographFileName);
            sb.Append("<div class=\"cs-meta-line\">").Append(Html(studyText)).Append("</div>");
        }
        sb.Append("</div>");
        sb.Append("</header>");

        // Step 2b: Optional print-only Patient Identification card (never persisted).
        if (hasPatient && options.Patient is { } patient)
        {
            AppendPatientCard(sb, patient, labels);
        }

        // Step 3: Summary KPI strip (Present, Sound, Pathology, Absent).
        sb.Append("<section class=\"cs-kpi-row\">");
        AppendKpi(sb, presentCount, labels.PresentLabel, "is-neutral");
        AppendKpi(sb, soundCount, labels.SoundLabel, "is-sound");
        AppendKpi(sb, pathologyCount, labels.PathologyLabel, "is-pathology");
        AppendKpi(sb, absentCount, labels.AbsentLabel, "is-absent");
        sb.Append("</section>");

        // Step 4 (Page 1): 4-Quadrant color-coded vector SVG odontogram diagram + clinical legend.
        sb.Append("<section class=\"cs-section cs-block-keep\">");
        sb.Append("<h2 class=\"cs-section-title\">").Append(Html(labels.OdontogramHeading)).Append("</h2>");
        sb.Append("<div class=\"cs-odontogram-card\">");
        sb.Append(BuildOdontogramSvg(input.Teeth, labels));
        sb.Append("<div class=\"cs-legend\">");
        AppendLegendItem(sb, "#15803d", "#dcfce7", labels.SoundLabel, dashed: false);
        AppendLegendItem(sb, "#d97706", "#fef3c7", labels.CariesLabel, dashed: false);
        AppendLegendItem(sb, "#dc2626", "#fee2e2", labels.DeepCariesLabel, dashed: false);
        AppendLegendItem(sb, "#db2777", "#fce7f3", labels.PeriapicalLabel, dashed: false);
        AppendLegendItem(sb, "#7c3aed", "#ede9fe", labels.ImpactedLabel, dashed: false);
        AppendLegendItem(sb, "#9ca3af", "#f3f4f6", labels.AbsentLabel, dashed: true);
        sb.Append("</div></div></section>");

        // Step 5 (Page 1, directly under the odontogram): Annotated panoramic radiograph with vector SVG overlay.
        if (showAnnotatedXray)
        {
            AppendRadiographSection(
                sb,
                labels.RadiographHeading,
                input.RadiographDataUrl!,
                input.Teeth,
                input.ImageWidth,
                input.ImageHeight,
                xrayMaxHeightPx,
                includeOverlay: true);
        }

        // Step 5b (Page 1, directly under the annotated radiograph): Optional unobstructed original radiograph.
        if (showUnannotatedXray)
        {
            AppendRadiographSection(
                sb,
                labels.UnannotatedRadiographHeading,
                input.RadiographDataUrl!,
                input.Teeth,
                input.ImageWidth,
                input.ImageHeight,
                xrayMaxHeightPx,
                includeOverlay: false);
        }

        // Step 6 (Page 1): Optional clinician / archiving notes callout (HTML-escaped).
        if (!string.IsNullOrWhiteSpace(options.ClinicianNote))
        {
            sb.Append("<section class=\"cs-section cs-block-keep\">");
            sb.Append("<h2 class=\"cs-section-title\">").Append(Html(labels.NotesHeading)).Append("</h2>");
            sb.Append("<div class=\"cs-notes-box\">")
                .Append(Html(options.ClinicianNote.Trim()).Replace("\r\n", "<br/>", StringComparison.Ordinal).Replace("\n", "<br/>", StringComparison.Ordinal))
                .Append("</div></section>");
        }

        // Close Page 1 container.
        sb.Append("</div>");

        // Visual Page-2 divider shown in the live on-screen preview (hidden when printing/exporting PDF).
        sb.Append("<div class=\"cs-page-break-preview\" aria-hidden=\"true\"><span>")
            .Append(Html(labels.PageTwoDivider))
            .Append("</span></div>");

        // Page 2 container (Structured Findings Table + 2 cm spacer + Disclaimer filling full A4 page height).
        var tableTeeth = SelectTableTeeth(input.Teeth, options.IncludeAllTeeth);
        var stretchTableToFill = tableTeeth.Count >= 16;
        sb.Append("<div class=\"cs-page cs-page-two cs-page-break-before\">");

        // Compact single-line patient identification repeat at top of Page 2 when supplied (prevents chart mix-ups).
        if (hasPatient && options.Patient is { } pageTwoPatient)
        {
            AppendCompactPatientStrip(sb, pageTwoPatient, labels);
        }

        // Step 7 (Page 2): Structured findings table filling available height above the 2 cm spacer.
        sb.Append("<section class=\"cs-section cs-findings-section").Append(stretchTableToFill ? " cs-findings-fill" : string.Empty).Append("\">");
        sb.Append("<h2 class=\"cs-section-title\">").Append(Html(labels.FindingsHeading)).Append("</h2>");

        if (tableTeeth.Count == 0)
        {
            sb.Append("<p class=\"cs-empty-findings\">").Append(Html(labels.NoFindingsNote)).Append("</p>");
        }
        else
        {
            sb.Append("<table class=\"cs-table").Append(stretchTableToFill ? " cs-table-fill" : string.Empty).Append("\"><thead><tr>");
            sb.Append("<th class=\"cs-col-fdi\">").Append(Html(labels.ColFdi)).Append("</th>");
            sb.Append("<th class=\"cs-col-tooth\">").Append(Html(labels.ColTooth)).Append("</th>");
            sb.Append("<th>").Append(Html(labels.ColStatus)).Append("</th>");
            sb.Append("<th class=\"cs-col-origin\">").Append(Html(labels.ColConfidence)).Append("</th>");
            sb.Append("</tr></thead><tbody>");

            foreach (var tooth in tableTeeth)
            {
                var (stroke, fill, textTone) = GetToothPalette(tooth);
                var statusText = labels.FormatToothStatus(tooth);
                var toothName = labels.FormatToothName(tooth.Fdi);
                var originText = FormatOriginText(tooth, labels);

                sb.Append("<tr>");
                sb.Append("<td class=\"cs-col-fdi\"><strong>").Append(Html(tooth.Fdi)).Append("</strong></td>");
                sb.Append("<td class=\"cs-col-tooth\">").Append(Html(toothName)).Append("</td>");
                sb.Append("<td><span class=\"cs-badge\" style=\"background:").Append(fill)
                    .Append(";border-color:").Append(stroke)
                    .Append(";color:").Append(textTone).Append(";\">")
                    .Append(Html(statusText)).Append("</span></td>");
                sb.Append("<td class=\"cs-col-origin\">").Append(Html(originText)).Append("</td>");
                sb.Append("</tr>");
            }

            sb.Append("</tbody></table>");
        }
        sb.Append("</section>");

        // Dedicated 2 cm (20 mm) spacer separating the bottom of the findings table from the disclaimer.
        sb.Append("<div class=\"cs-page-two-spacer").Append(stretchTableToFill ? " is-fixed-2cm" : " is-flex-min-2cm").Append("\" aria-hidden=\"true\"></div>");

        // Step 8: Prominent non-diagnostic clinical & regulatory disclaimer + footer attribution.
        sb.Append("<footer class=\"cs-disclaimer cs-block-keep\">");
        sb.Append("<div class=\"cs-disclaimer-title\">").Append(Html(labels.DisclaimerHeading)).Append("</div>");
        sb.Append("<p class=\"cs-disclaimer-body\">").Append(Html(labels.DisclaimerBody)).Append("</p>");
        sb.Append("<div class=\"cs-footer-meta\">");
        sb.Append("<span>").Append(Html(labels.CopyrightLine)).Append("</span>");
        if (!string.IsNullOrWhiteSpace(input.ImageHash))
        {
            var shortHash = input.ImageHash.Length > 12 ? input.ImageHash[..12] : input.ImageHash;
            sb.Append("<span>SHA-256: ").Append(Html(shortHash)).Append("</span>");
        }
        sb.Append("</div></footer>");
        sb.Append("</div>");
        sb.Append("</article>");
        return sb.ToString();
    }

    /// <summary>
    /// Builds a clean, structured plain-text version of the clinical summary sheet for clipboard
    /// pasting into dental practice management systems, patient notes, or email.
    /// </summary>
    /// <param name="input">Analyzed radiograph and 32-tooth chart snapshot.</param>
    /// <param name="options">Section inclusion options and optional clinician note.</param>
    /// <param name="labels">Localized display labels.</param>
    /// <returns>Multi-line plain-text summary report.</returns>
    public static string BuildPlainTextSummary(
        ClinicalSummaryInput input,
        ClinicalSummaryOptions options,
        ClinicalSummaryLabels labels)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(labels);

        var timestamp = input.GeneratedAtLocal ?? DateTimeOffset.Now;
        var presentCount = input.Teeth.Count(t => t.IsPresent);
        var soundCount = input.Teeth.Count(t => t.IsPresent && t.IsSound);
        var pathologyCount = input.Teeth.Count(t => t.IsPresent && !t.IsSound);
        var absentCount = input.Teeth.Count(t => !t.IsPresent);
        var modifiedCount = input.Teeth.Count(t => t.IsModified);

        var sb = new StringBuilder(2048);
        sb.AppendLine(CultureInfo.CurrentCulture, $"DentalAI v{input.AppVersion.FullVersion} — {labels.DocumentTitle}");
        sb.AppendLine(string.Format(
            CultureInfo.CurrentCulture,
            labels.GeneratedAtFormat,
            timestamp.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)));
        if (!string.IsNullOrWhiteSpace(input.RadiographFileName))
        {
            sb.AppendLine(string.Format(CultureInfo.CurrentCulture, labels.SourceFileFormat, input.RadiographFileName));
        }

        sb.AppendLine(modifiedCount > 0
            ? string.Format(CultureInfo.CurrentCulture, labels.StatusClinicianReviewedFormat, modifiedCount)
            : labels.StatusPreliminaryAi);
        sb.AppendLine(CultureInfo.CurrentCulture, $"{labels.PresentLabel}: {presentCount} | {labels.SoundLabel}: {soundCount} | {labels.PathologyLabel}: {pathologyCount} | {labels.AbsentLabel}: {absentCount}");
        sb.AppendLine();

        if (options.Patient is { HasAny: true } patient)
        {
            sb.AppendLine(CultureInfo.CurrentCulture, $"{labels.PatientHeading}: {FormatPatientSummaryLine(patient, labels)}");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(options.ClinicianNote))
        {
            sb.AppendLine(CultureInfo.CurrentCulture, $"{labels.NotesHeading}:");
            sb.AppendLine(options.ClinicianNote.Trim());
            sb.AppendLine();
        }

        sb.AppendLine(CultureInfo.CurrentCulture, $"{labels.FindingsHeading}:");
        var tableTeeth = SelectTableTeeth(input.Teeth, options.IncludeAllTeeth);
        if (tableTeeth.Count == 0)
        {
            sb.AppendLine(CultureInfo.CurrentCulture, $"- {labels.NoFindingsNote}");
        }
        else
        {
            foreach (var tooth in tableTeeth)
            {
                var status = labels.FormatToothStatus(tooth);
                var origin = FormatOriginText(tooth, labels);
                sb.AppendLine(CultureInfo.CurrentCulture, $"- FDI {tooth.Fdi} ({labels.FormatToothName(tooth.Fdi)}): {status} [{origin}]");
            }
        }

        sb.AppendLine();
        sb.AppendLine(CultureInfo.CurrentCulture, $"{labels.DisclaimerHeading}:");
        sb.AppendLine(labels.DisclaimerBody);
        sb.AppendLine(labels.CopyrightLine);
        return sb.ToString();
    }

    /// <summary>
    /// Generates a pure inline vector SVG diagram of the 4-quadrant permanent FDI odontogram
    /// (<c>Q1 18..11 | Q2 21..28</c> above and <c>Q4 48..41 | Q3 31..38</c> below).
    /// </summary>
    /// <param name="teeth">Consolidated 32-tooth FDI chart.</param>
    /// <param name="labels">Localized quadrant headings.</param>
    /// <returns>Vector SVG markup string.</returns>
    public static string BuildOdontogramSvg(IReadOnlyList<ToothResult> teeth, ClinicalSummaryLabels labels)
    {
        ArgumentNullException.ThrowIfNull(teeth);
        ArgumentNullException.ThrowIfNull(labels);

        var byFdi = teeth.ToDictionary(t => t.Fdi, StringComparer.Ordinal);
        var sb = new StringBuilder(6144);
        sb.Append("<svg class=\"cs-odontogram-svg\" viewBox=\"0 0 820 176\" xmlns=\"http://www.w3.org/2000/svg\" role=\"img\" aria-label=\"")
            .Append(Html(labels.OdontogramHeading)).Append("\">");

        // Quadrant headers
        sb.Append("<text x=\"398\" y=\"16\" text-anchor=\"end\" font-size=\"10\" font-weight=\"600\" fill=\"#4b5959\">")
            .Append(Html(labels.QuadrantQ1)).Append("</text>");
        sb.Append("<text x=\"422\" y=\"16\" text-anchor=\"start\" font-size=\"10\" font-weight=\"600\" fill=\"#4b5959\">")
            .Append(Html(labels.QuadrantQ2)).Append("</text>");
        sb.Append("<text x=\"398\" y=\"168\" text-anchor=\"end\" font-size=\"10\" font-weight=\"600\" fill=\"#4b5959\">")
            .Append(Html(labels.QuadrantQ4)).Append("</text>");
        sb.Append("<text x=\"422\" y=\"168\" text-anchor=\"start\" font-size=\"10\" font-weight=\"600\" fill=\"#4b5959\">")
            .Append(Html(labels.QuadrantQ3)).Append("</text>");

        // Centerline & arch divider
        sb.Append("<line x1=\"410\" y1=\"22\" x2=\"410\" y2=\"154\" stroke=\"#cbd5d5\" stroke-width=\"1.5\" />");
        sb.Append("<line x1=\"16\" y1=\"88\" x2=\"804\" y2=\"88\" stroke=\"#d8e2e2\" stroke-width=\"1\" stroke-dasharray=\"4 3\" />");

        // Render all 4 quadrants: 16 circles per arch (8 left of midline, 8 right of midline)
        AppendQuadrantRow(sb, Q1Order, byFdi, startX: 44, stepX: 47, centerY: 54);
        AppendQuadrantRow(sb, Q2Order, byFdi, startX: 447, stepX: 47, centerY: 54);
        AppendQuadrantRow(sb, Q4Order, byFdi, startX: 44, stepX: 47, centerY: 122);
        AppendQuadrantRow(sb, Q3Order, byFdi, startX: 447, stepX: 47, centerY: 122);

        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>
    /// Builds a filesystem-safe suggested <c>.pdf</c> filename from the source radiograph name
    /// (falling back to a UTC timestamp when unnamed).
    /// </summary>
    /// <param name="radiographFileName">Optional source radiograph filename.</param>
    /// <param name="timestampUtc">Optional timestamp override.</param>
    /// <returns>Sanitized filename ending in <c>.pdf</c>.</returns>
    public static string BuildSuggestedPdfFileName(string? radiographFileName, DateTimeOffset? timestampUtc = null)
    {
        var stem = Path.GetFileNameWithoutExtension(radiographFileName ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(stem))
        {
            var safe = new string(stem
                .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')
                .ToArray())
                .Trim('_');

            if (!string.IsNullOrEmpty(safe))
            {
                return $"{safe}_clinical_summary.pdf";
            }
        }

        var ts = (timestampUtc ?? DateTimeOffset.UtcNow).ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);
        return $"dentalai_clinical_summary_{ts}.pdf";
    }

    /// <summary>Appends 8 circular tooth glyphs for one quadrant row in the odontogram SVG.</summary>
    private static void AppendQuadrantRow(
        StringBuilder sb,
        string[] fdiOrder,
        Dictionary<string, ToothResult> byFdi,
        int startX,
        int stepX,
        int centerY)
    {
        for (var i = 0; i < fdiOrder.Length; i++)
        {
            var fdi = fdiOrder[i];
            byFdi.TryGetValue(fdi, out var tooth);
            var cx = startX + (i * stepX);
            var (stroke, fill, textTone) = tooth is not null
                ? GetToothPalette(tooth)
                : ("#9ca3af", "#f3f4f6", "#6b7280");
            var dash = tooth is null || !tooth.IsPresent ? " stroke-dasharray=\"3 2\"" : string.Empty;

            sb.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{cx}\" cy=\"{centerY}\" r=\"18\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"2\"{dash} />");
            sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{cx}\" y=\"{centerY + 4}\" text-anchor=\"middle\" font-size=\"12\" font-weight=\"700\" fill=\"{textTone}\">{Html(fdi)}</text>");

            // Clinician-modified marker dot (top-left of circle)
            if (tooth is { IsModified: true })
            {
                sb.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{cx - 13}\" cy=\"{centerY - 13}\" r=\"4\" fill=\"#006a6a\" stroke=\"#ffffff\" stroke-width=\"1.2\" />");
            }

            // Multi-pathology count badge (top-right of circle)
            if (tooth is { Pathologies.Count: > 1 })
            {
                sb.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{cx + 13}\" cy=\"{centerY - 13}\" r=\"7\" fill=\"#dc2626\" stroke=\"#ffffff\" stroke-width=\"1\" />");
                sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{cx + 13}\" y=\"{centerY - 10}\" text-anchor=\"middle\" font-size=\"8\" font-weight=\"700\" fill=\"#ffffff\">+{tooth.Pathologies.Count - 1}</text>");
            }
        }
    }

    /// <summary>
    /// Appends a radiograph card sized to <paramref name="maxHeightPx"/> while preserving the exact
    /// native aspect ratio so any overlaid SVG contours remain pixel-aligned and dual radiographs
    /// fit cleanly onto A4 Page 1 alongside the odontogram.
    /// </summary>
    private static void AppendRadiographSection(
        StringBuilder sb,
        string heading,
        string dataUrl,
        IReadOnlyList<ToothResult> teeth,
        int imageWidth,
        int imageHeight,
        int maxHeightPx,
        bool includeOverlay)
    {
        var kindClass = includeOverlay ? "cs-radiograph-annotated" : "cs-radiograph-unannotated";
        sb.Append("<section class=\"cs-section cs-block-keep ").Append(kindClass).Append("\">");
        sb.Append("<h2 class=\"cs-section-title\">").Append(Html(heading)).Append("</h2>");
        sb.Append("<div class=\"cs-radiograph-frame\">");
        if (imageWidth > 0 && imageHeight > 0)
        {
            var maxWidthPx = Math.Max(160, (int)Math.Round(maxHeightPx * (imageWidth / (double)imageHeight)));
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"cs-radiograph-stage\" style=\"width:100%;max-width:{maxWidthPx}px;aspect-ratio:{imageWidth}/{imageHeight};\">");
            sb.Append("<img class=\"cs-radiograph-img\" src=\"").Append(Html(dataUrl)).Append("\" alt=\"\" />");
            if (includeOverlay)
            {
                sb.Append(BuildRadiographOverlaySvg(teeth, imageWidth, imageHeight));
            }
            sb.Append("</div>");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"<img class=\"cs-radiograph-img\" style=\"max-height:{maxHeightPx}px;\" src=\"")
                .Append(Html(dataUrl)).Append("\" alt=\"\" />");
        }
        sb.Append("</div></section>");
    }

    /// <summary>Builds a crisp vector SVG contour + FDI label overlay layered on top of the radiograph snapshot.</summary>
    private static string BuildRadiographOverlaySvg(IReadOnlyList<ToothResult> teeth, int width, int height)
    {
        var strokeWidth = MathF.Max(1.6f, MathF.Round(width / 460f));
        var fontSize = MathF.Max(14f, MathF.Round(width / 72f));
        var pillWidth = fontSize * 1.95f;
        var pillHeight = fontSize * 1.32f;

        var sb = new StringBuilder(4096);
        sb.Append(CultureInfo.InvariantCulture, $"<svg class=\"cs-radiograph-overlay\" viewBox=\"0 0 {width} {height}\" preserveAspectRatio=\"xMidYMid meet\" xmlns=\"http://www.w3.org/2000/svg\" aria-hidden=\"true\">");

        foreach (var tooth in teeth.Where(t => t.IsPresent && t.HasGeometry).OrderBy(t => t.IsSound ? 0 : 1))
        {
            var (stroke, _, _) = GetToothPalette(tooth);
            if (tooth.Polygon.Count >= 3)
            {
                sb.Append("<polygon points=\"");
                for (var i = 0; i < tooth.Polygon.Count; i++)
                {
                    if (i > 0) sb.Append(' ');
                    sb.Append(CultureInfo.InvariantCulture, $"{tooth.Polygon[i].X:0.#},{tooth.Polygon[i].Y:0.#}");
                }
                sb.Append(CultureInfo.InvariantCulture, $"\" fill=\"{stroke}\" fill-opacity=\"0.16\" stroke=\"{stroke}\" stroke-width=\"{strokeWidth:0.#}\" stroke-linejoin=\"round\" />");
            }
            else
            {
                sb.Append(CultureInfo.InvariantCulture, $"<rect x=\"{tooth.X1:0.#}\" y=\"{tooth.Y1:0.#}\" width=\"{MathF.Max(1, tooth.X2 - tooth.X1):0.#}\" height=\"{MathF.Max(1, tooth.Y2 - tooth.Y1):0.#}\" fill=\"{stroke}\" fill-opacity=\"0.14\" stroke=\"{stroke}\" stroke-width=\"{strokeWidth:0.#}\" />");
            }

            // Place FDI pill badge cleanly near crown midline.
            var cx = (tooth.X1 + tooth.X2) * 0.5f;
            var isUpper = tooth.Fdi.Length == 2 && tooth.Fdi[0] is '1' or '2';
            var cy = isUpper
                ? MathF.Min(height - (pillHeight * 0.6f), tooth.Y2 - (pillHeight * 0.3f))
                : MathF.Max(pillHeight * 0.6f, tooth.Y1 + (pillHeight * 0.3f));

            sb.Append(CultureInfo.InvariantCulture, $"<rect x=\"{cx - (pillWidth * 0.5f):0.#}\" y=\"{cy - (pillHeight * 0.5f):0.#}\" width=\"{pillWidth:0.#}\" height=\"{pillHeight:0.#}\" rx=\"{pillHeight * 0.45f:0.#}\" fill=\"{stroke}\" fill-opacity=\"0.92\" />");
            sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{cx:0.#}\" y=\"{cy + (fontSize * 0.35f):0.#}\" text-anchor=\"middle\" font-size=\"{fontSize:0.#}\" font-weight=\"700\" fill=\"#ffffff\">{Html(tooth.Fdi)}</text>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>
    /// Filters and sorts teeth for the structured findings table in clockwise odontogram reading order
    /// (<c>18..11 → 21..28 → 38..31 → 41..48</c>) according to <paramref name="includeAllTeeth"/>.
    /// </summary>
    private static List<ToothResult> SelectTableTeeth(IReadOnlyList<ToothResult> teeth, bool includeAllTeeth) =>
        (includeAllTeeth
            ? teeth
            : teeth.Where(t => !t.IsSound && t.IsPresent || t.IsModified))
        .OrderBy(t => ClockwiseFdiRank.TryGetValue(t.Fdi, out var rank) ? rank : int.MaxValue)
        .ThenBy(t => t.Fdi, StringComparer.Ordinal)
        .ToList();

    /// <summary>Formats the confidence / origin column label for a single tooth.</summary>
    private static string FormatOriginText(ToothResult tooth, ClinicalSummaryLabels labels)
    {
        if (tooth.IsModified)
        {
            return labels.OriginClinicianEdited;
        }

        if (!tooth.IsPresent)
        {
            return labels.OriginNotDetected;
        }

        if (tooth.IsManualContour || tooth.ToothScore <= 0f)
        {
            return labels.ManualShortLabel;
        }

        return string.Format(
            CultureInfo.CurrentCulture,
            labels.OriginAiFormat,
            tooth.ToothScore.ToString("P0", CultureInfo.CurrentCulture));
    }

    /// <summary>Resolves the clinical light-mode print palette <c>(Stroke, Fill, Text)</c> for a tooth.</summary>
    private static (string Stroke, string Fill, string Text) GetToothPalette(ToothResult tooth)
    {
        if (!tooth.IsPresent)
        {
            return ("#9ca3af", "#f3f4f6", "#4b5563");
        }

        if (tooth.IsSound || tooth.Pathologies.Count == 0)
        {
            return ("#15803d", "#dcfce7", "#14532d");
        }

        // Priority order matching Home.razor: Deep Caries > Periapical > Caries > Impacted.
        if (tooth.Pathologies.Any(p => p.Kind == PathologyKind.DeepCaries))
        {
            return ("#dc2626", "#fee2e2", "#7f1d1d");
        }
        if (tooth.Pathologies.Any(p => p.Kind == PathologyKind.PeriapicalLesion))
        {
            return ("#db2777", "#fce7f3", "#831843");
        }
        if (tooth.Pathologies.Any(p => p.Kind == PathologyKind.Caries))
        {
            return ("#d97706", "#fef3c7", "#78350f");
        }

        return ("#7c3aed", "#ede9fe", "#4c1d95");
    }

    /// <summary>Appends the Page-1 Patient Identification card with strictly HTML-encoded fields.</summary>
    private static void AppendPatientCard(StringBuilder sb, PatientIdentification patient, ClinicalSummaryLabels labels)
    {
        sb.Append("<section class=\"cs-patient-card cs-block-keep\">");
        sb.Append("<span class=\"cs-patient-heading\">").Append(Html(labels.PatientHeading)).Append("</span>");
        sb.Append("<div class=\"cs-patient-grid\">");
        if (!string.IsNullOrWhiteSpace(patient.FamilyName))
        {
            AppendPatientField(sb, labels.PatientFamilyNameLabel, FormatFamilyNameUppercase(patient.FamilyName));
        }
        if (!string.IsNullOrWhiteSpace(patient.FirstName))
        {
            AppendPatientField(sb, labels.PatientFirstNameLabel, FormatFirstNamePascalCase(patient.FirstName));
        }
        if (!string.IsNullOrWhiteSpace(patient.DateOfBirth))
        {
            AppendPatientField(sb, labels.PatientDobLabel, patient.DateOfBirth.Trim());
        }
        if (!string.IsNullOrWhiteSpace(patient.IdentificationNumber))
        {
            AppendPatientField(sb, labels.PatientIdLabel, patient.IdentificationNumber.Trim());
        }
        sb.Append("</div></section>");
    }

    /// <summary>Appends one label/value cell inside the Page-1 Patient Identification card.</summary>
    private static void AppendPatientField(StringBuilder sb, string label, string value)
    {
        sb.Append("<div class=\"cs-patient-field\"><span class=\"cs-patient-lbl\">")
            .Append(Html(label)).Append("</span><strong class=\"cs-patient-val\">")
            .Append(Html(value)).Append("</strong></div>");
    }

    /// <summary>Appends a compact one-line patient identity banner at the top of Page 2.</summary>
    private static void AppendCompactPatientStrip(StringBuilder sb, PatientIdentification patient, ClinicalSummaryLabels labels)
    {
        sb.Append("<div class=\"cs-patient-strip\"><strong>")
            .Append(Html(labels.PatientHeading)).Append(":</strong> ")
            .Append(Html(FormatPatientSummaryLine(patient, labels)))
            .Append("</div>");
    }

    /// <summary>Formats non-empty patient identification fields into a single readable summary line.</summary>
    private static string FormatPatientSummaryLine(PatientIdentification patient, ClinicalSummaryLabels labels)
    {
        var parts = new List<string>(4);
        var fullName = string.Join(" ", new[]
        {
            string.IsNullOrWhiteSpace(patient.FamilyName) ? null : FormatFamilyNameUppercase(patient.FamilyName),
            string.IsNullOrWhiteSpace(patient.FirstName) ? null : FormatFirstNamePascalCase(patient.FirstName)
        }.Where(s => s is not null));

        if (!string.IsNullOrEmpty(fullName))
        {
            parts.Add(fullName);
        }
        if (!string.IsNullOrWhiteSpace(patient.DateOfBirth))
        {
            parts.Add($"{labels.PatientDobLabel}: {patient.DateOfBirth.Trim()}");
        }
        if (!string.IsNullOrWhiteSpace(patient.IdentificationNumber))
        {
            parts.Add($"{labels.PatientIdLabel}: {patient.IdentificationNumber.Trim()}");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Formats a patient family name strictly in uppercase using the active culture.</summary>
    /// <param name="raw">Raw family name input.</param>
    /// <returns>Trimmed uppercase family name.</returns>
    public static string FormatFamilyNameUppercase(string raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().ToUpper(CultureInfo.CurrentCulture);

    /// <summary>
    /// Formats a patient first name in Pascal / Title Case (capitalizing the initial letter of each
    /// space-, hyphen-, or apostrophe-delimited segment, e.g. <c>"jean-luc"</c> → <c>"Jean-Luc"</c>,
    /// <c>"MARIE CLAIRE"</c> → <c>"Marie Claire"</c>).
    /// </summary>
    /// <param name="raw">Raw first name input.</param>
    /// <returns>Trimmed Pascal-cased first name.</returns>
    public static string FormatFirstNamePascalCase(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var culture = CultureInfo.CurrentCulture;
        var lowered = raw.Trim().ToLower(culture);
        var chars = lowered.ToCharArray();
        var capitalizeNext = true;

        for (var i = 0; i < chars.Length; i++)
        {
            var ch = chars[i];
            if (char.IsWhiteSpace(ch) || ch is '-' or '\'' or '\u2019')
            {
                capitalizeNext = true;
            }
            else if (capitalizeNext && char.IsLetter(ch))
            {
                chars[i] = char.ToUpper(ch, culture);
                capitalizeNext = false;
            }
            else
            {
                capitalizeNext = false;
            }
        }

        return new string(chars);
    }

    /// <summary>Appends a single KPI summary card to the HTML buffer.</summary>
    private static void AppendKpi(StringBuilder sb, int count, string label, string toneClass)
    {
        sb.Append("<div class=\"cs-kpi ").Append(toneClass).Append("\">");
        sb.Append("<span class=\"cs-kpi-val\">").Append(count.ToString(CultureInfo.CurrentCulture)).Append("</span>");
        sb.Append("<span class=\"cs-kpi-lbl\">").Append(Html(label)).Append("</span>");
        sb.Append("</div>");
    }

    /// <summary>Appends a single color-coded clinical legend item below the odontogram SVG.</summary>
    private static void AppendLegendItem(StringBuilder sb, string stroke, string fill, string label, bool dashed)
    {
        var borderStyle = dashed ? "dashed" : "solid";
        sb.Append("<span class=\"cs-legend-item\"><span class=\"cs-legend-dot\" style=\"background:")
            .Append(fill).Append(";border:2px ").Append(borderStyle).Append(' ').Append(stroke)
            .Append(";\"></span>").Append(Html(label)).Append("</span>");
    }

    /// <summary>Validates that an embedded snapshot URL is strictly a base64 raster <c>data:image/</c> URI.</summary>
    private static bool IsSafeImageDataUrl(string url) =>
        url.StartsWith("data:image/jpeg;base64,", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("data:image/webp;base64,", StringComparison.OrdinalIgnoreCase);

    /// <summary>HTML-encodes arbitrary dynamic strings to prevent markup injection.</summary>
    private static string Html(string value) => WebUtility.HtmlEncode(value);

    /// <summary>Minimal inline DentalAI emblem SVG rendered in the sheet header (100% offline).</summary>
    private const string InlineToothLogoSvg =
        "<svg class=\"cs-logo\" viewBox=\"0 0 40 40\" xmlns=\"http://www.w3.org/2000/svg\" aria-hidden=\"true\">" +
        "<rect width=\"40\" height=\"40\" rx=\"10\" fill=\"#006a6a\" />" +
        "<path d=\"M14 11c-2.8 0-5 2.4-5 5.6 0 2.5.9 5.5 2 8.7.9 2.6 1.8 4.7 3.1 4.7 1.1 0 1.7-1.6 2.3-3.6.5-1.6 1.3-2.4 3.6-2.4s3.1.8 3.6 2.4c.6 2 1.2 3.6 2.3 3.6 1.3 0 2.2-2.1 3.1-4.7 1.1-3.2 2-6.2 2-8.7 0-3.2-2.2-5.6-5-5.6-1.9 0-3.3.9-4.5 1.8-.9.6-2.1.6-3 0-1.2-.9-2.6-1.8-4.5-1.8z\" fill=\"#ffffff\" />" +
        "</svg>";

    /// <summary>Scoped light-theme clinical print stylesheet embedded alongside the summary HTML.</summary>
    private const string ScopedPrintStyles = """
        <style>
        .cs-sheet {
            font-family: 'Roboto', 'Segoe UI', system-ui, -apple-system, sans-serif;
            color: #161d1d;
            background: #ffffff;
            padding: 18px 22px;
            border-radius: 10px;
            line-height: 1.42;
            font-size: 12px;
            -webkit-print-color-adjust: exact;
            print-color-adjust: exact;
        }
        .cs-header {
            display: flex;
            align-items: flex-start;
            justify-content: space-between;
            gap: 16px;
            padding-bottom: 12px;
            border-bottom: 2px solid #006a6a;
            margin-bottom: 12px;
        }
        .cs-brand {
            display: flex;
            align-items: center;
            gap: 11px;
        }
        .cs-logo {
            width: 38px;
            height: 38px;
            flex-shrink: 0;
        }
        .cs-brand-row {
            display: flex;
            align-items: center;
            gap: 7px;
        }
        .cs-brand-name {
            font-size: 13px;
            font-weight: 700;
            color: #006a6a;
            letter-spacing: 0.02em;
        }
        .cs-version-pill {
            font-size: 10px;
            font-weight: 700;
            padding: 1px 7px;
            border-radius: 999px;
            background: #e3f3f3;
            color: #004f4f;
        }
        .cs-doc-title {
            margin: 2px 0 0;
            font-size: 17px;
            font-weight: 700;
            color: #101818;
        }
        .cs-meta-col {
            text-align: right;
            flex-shrink: 0;
        }
        .cs-status-pill {
            display: inline-block;
            padding: 3px 9px;
            border-radius: 999px;
            font-size: 10.5px;
            font-weight: 700;
            margin-bottom: 4px;
        }
        .cs-status-pill.is-ai {
            background: #fef3c7;
            color: #78350f;
            border: 1px solid #d97706;
        }
        .cs-status-pill.is-reviewed {
            background: #d3e4ff;
            color: #041c35;
            border: 1px solid #4b607c;
        }
        .cs-meta-line {
            font-size: 10.5px;
            color: #4b5959;
        }
        .cs-patient-card {
            display: flex;
            align-items: center;
            gap: 12px;
            padding: 7px 11px;
            margin-bottom: 10px;
            border-radius: 7px;
            background: #eef6f6;
            border: 1px solid #b8d6d6;
        }
        .cs-patient-heading {
            font-size: 10px;
            font-weight: 700;
            text-transform: uppercase;
            letter-spacing: 0.05em;
            color: #005858;
            flex-shrink: 0;
        }
        .cs-patient-grid {
            display: flex;
            flex-wrap: wrap;
            gap: 6px 18px;
            flex: 1 1 auto;
        }
        .cs-patient-field {
            display: inline-flex;
            align-items: baseline;
            gap: 5px;
            font-size: 11px;
        }
        .cs-patient-lbl {
            color: #4b5959;
            font-size: 10px;
        }
        .cs-patient-val {
            color: #101818;
            font-weight: 700;
        }
        .cs-patient-strip {
            padding: 4px 10px;
            margin-bottom: 7px;
            border-radius: 5px;
            background: #eef6f6;
            border: 1px solid #c2dddd;
            font-size: 10px;
            color: #162222;
            flex-shrink: 0;
        }
        .cs-dual-xrays .cs-patient-card {
            padding: 5px 9px;
            margin-bottom: 7px;
        }
        .cs-kpi-row {
            display: grid;
            grid-template-columns: repeat(4, 1fr);
            gap: 8px;
            margin-bottom: 12px;
        }
        .cs-kpi {
            display: flex;
            flex-direction: column;
            align-items: center;
            padding: 7px 8px;
            border-radius: 8px;
            border: 1px solid #d5dfdf;
            background: #f6fafa;
        }
        .cs-kpi.is-sound { background: #dcfce7; border-color: #86efac; color: #14532d; }
        .cs-kpi.is-pathology { background: #fee2e2; border-color: #fca5a5; color: #7f1d1d; }
        .cs-kpi.is-absent { background: #f3f4f6; border-color: #d1d5db; color: #374151; }
        .cs-kpi-val { font-size: 16px; font-weight: 700; line-height: 1.1; }
        .cs-kpi-lbl { font-size: 10px; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; margin-top: 2px; }
        .cs-section { margin-bottom: 12px; }
        .cs-block-keep { break-inside: avoid; page-break-inside: avoid; }
        .cs-section-title {
            margin: 0 0 6px;
            font-size: 11.5px;
            font-weight: 700;
            text-transform: uppercase;
            letter-spacing: 0.05em;
            color: #006a6a;
        }
        .cs-radiograph-frame {
            display: flex;
            justify-content: center;
            width: 100%;
            border-radius: 8px;
            overflow: hidden;
            background: #080c0c;
            border: 1px solid #cbd5d5;
            line-height: 0;
        }
        .cs-radiograph-stage {
            position: relative;
            width: 100%;
            height: auto;
        }
        .cs-dual-xrays .cs-header {
            padding-bottom: 8px;
            margin-bottom: 8px;
        }
        .cs-dual-xrays .cs-kpi-row {
            margin-bottom: 8px;
            gap: 6px;
        }
        .cs-dual-xrays .cs-kpi {
            padding: 5px 6px;
        }
        .cs-dual-xrays .cs-section {
            margin-bottom: 8px;
        }
        .cs-dual-xrays .cs-section-title {
            margin: 0 0 4px;
            font-size: 10.5px;
        }
        .cs-dual-xrays .cs-odontogram-card {
            padding: 5px 8px;
        }
        .cs-dual-xrays .cs-odontogram-svg {
            max-height: 132px;
        }
        .cs-dual-xrays .cs-legend {
            margin-top: 4px;
            padding-top: 4px;
            gap: 6px 12px;
            font-size: 9.5px;
        }
        .cs-page-break-preview {
            display: flex;
            align-items: center;
            gap: 10px;
            margin: 16px 0 12px;
            color: #4b5959;
            font-size: 10px;
            font-weight: 700;
            text-transform: uppercase;
            letter-spacing: 0.06em;
        }
        .cs-page-break-preview::before,
        .cs-page-break-preview::after {
            content: "";
            flex: 1 1 auto;
            border-top: 1.5px dashed #94a8a8;
        }
        .cs-page-break-before {
            break-before: page;
            page-break-before: always;
        }
        .cs-radiograph-img {
            display: block;
            width: 100%;
            height: 100%;
            object-fit: contain;
        }
        .cs-radiograph-overlay {
            position: absolute;
            inset: 0;
            width: 100%;
            height: 100%;
            pointer-events: none;
        }
        .cs-odontogram-card {
            border: 1px solid #d5dfdf;
            border-radius: 8px;
            padding: 8px 10px;
            background: #fbfdfd;
        }
        .cs-odontogram-svg {
            display: block;
            width: 100%;
            height: auto;
        }
        .cs-legend {
            display: flex;
            flex-wrap: wrap;
            justify-content: center;
            gap: 10px 14px;
            margin-top: 6px;
            padding-top: 6px;
            border-top: 1px solid #e4ecec;
            font-size: 10px;
            color: #3f4948;
        }
        .cs-legend-item {
            display: inline-flex;
            align-items: center;
            gap: 5px;
            font-weight: 500;
        }
        .cs-legend-dot {
            display: inline-block;
            width: 10px;
            height: 10px;
            border-radius: 50%;
            box-sizing: border-box;
        }
        .cs-notes-box {
            padding: 8px 11px;
            border-radius: 6px;
            border: 1px solid #cbd5d5;
            background: #f8fbfb;
            font-size: 11.5px;
            color: #1f2929;
        }
        .cs-table {
            width: 100%;
            border-collapse: collapse;
            font-size: 11px;
            line-height: 1.28;
        }
        .cs-table thead { display: table-header-group; }
        .cs-table tr { break-inside: avoid; page-break-inside: avoid; }
        .cs-table th {
            text-align: left;
            padding: 5.5px 8px;
            background: #e9f2f2;
            color: #0f2c2c;
            border-bottom: 1.5px solid #006a6a;
            font-weight: 700;
            font-size: 10.5px;
        }
        .cs-table td {
            padding: 4px 8px;
            border-bottom: 1px solid #e5ecec;
            vertical-align: middle;
        }
        .cs-table tbody tr:nth-child(even) { background: #f9fcfc; }
        .cs-col-fdi { width: 38px; white-space: nowrap; }
        .cs-col-tooth { white-space: nowrap; overflow: visible; }
        .cs-col-origin { width: 132px; text-align: right; color: #4b5959; white-space: nowrap; }
        .cs-table th.cs-col-origin { text-align: right; }
        .cs-badge {
            display: inline-block;
            padding: 1px 8px;
            border-radius: 999px;
            border: 1px solid;
            font-size: 10px;
            font-weight: 600;
            line-height: 1.3;
        }
        .cs-empty-findings {
            margin: 0;
            padding: 10px 12px;
            border-radius: 6px;
            background: #f0fdf4;
            border: 1px solid #86efac;
            color: #14532d;
            font-size: 11px;
        }
        .cs-findings-section {
            margin-bottom: 0;
        }
        .cs-page-two-spacer {
            height: 20mm;
            min-height: 20mm;
            flex: 0 0 20mm;
        }
        .cs-disclaimer {
            margin-top: 0;
            padding: 10px 13px;
            border-radius: 8px;
            background: #fff7ed;
            border: 1.5px solid #ea580c;
            color: #431407;
            flex-shrink: 0;
        }
        .cs-disclaimer-title {
            font-size: 10px;
            font-weight: 700;
            text-transform: uppercase;
            letter-spacing: 0.04em;
            margin-bottom: 3px;
            color: #9a3412;
        }
        .cs-disclaimer-body {
            margin: 0 0 6px;
            font-size: 9.8px;
            line-height: 1.42;
        }
        .cs-footer-meta {
            display: flex;
            justify-content: space-between;
            flex-wrap: wrap;
            gap: 8px;
            padding-top: 5px;
            border-top: 1px solid #fed7aa;
            font-size: 9.2px;
            color: #7c2d12;
        }
        @media print {
            .cs-sheet {
                padding: 0;
                border-radius: 0;
            }
            .cs-page {
                padding: 9mm 11mm;
                box-sizing: border-box;
            }
            .cs-page-two {
                display: flex;
                flex-direction: column;
                height: 295mm;
                min-height: 295mm;
                max-height: 295mm;
                box-sizing: border-box;
            }
            .cs-findings-section.cs-findings-fill {
                flex: 1 1 auto;
                display: flex;
                flex-direction: column;
                min-height: 0;
            }
            .cs-table.cs-table-fill {
                flex: 1 1 auto;
                height: 100%;
                font-size: 10.5px;
            }
            .cs-table.cs-table-fill td {
                padding: 2px 8px;
            }
            .cs-page-two-spacer.is-fixed-2cm {
                height: 20mm;
                min-height: 20mm;
                flex: 0 0 20mm;
            }
            .cs-page-two-spacer.is-flex-min-2cm {
                min-height: 20mm;
                flex: 1 0 20mm;
            }
            .cs-page-break-preview {
                display: none !important;
            }
        }
        </style>
        """;
}
