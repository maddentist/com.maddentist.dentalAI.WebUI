using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Material 3 modal dialog providing a live preview and multi-target export/print workflow for
/// DentalAI's Printable / PDF Clinical Summary Sheet (annotated panoramic radiograph, vector FDI
/// odontogram diagram, structured findings table, optional clinician note, and regulatory notice).
/// </summary>
public partial class ClinicalSummaryDialog
{
    /// <summary>Controls whether the modal dialog is visible.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>Analyzed radiograph and 32-tooth chart snapshot to format into the summary sheet.</summary>
    [Parameter]
    public ClinicalSummaryInput? SummaryInput { get; set; }

    /// <summary>
    /// Optional ephemeral patient identification extracted temporarily from the loaded radiograph
    /// during de-identification (held strictly in memory for this session; never saved).
    /// </summary>
    [Parameter]
    public EphemeralPatientInfo? InitialPatient { get; set; }

    /// <summary>Callback invoked when the user closes the dialog.</summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>Host-probed sharing capabilities determining whether native PDF save/share tiles appear.</summary>
    private ShareExportCapabilities _capabilities = new(CanCopyToClipboard: true, CanSaveToFile: false, CanNativeShare: false);

    /// <summary>True once host capabilities have been queried for the current session.</summary>
    private bool _capabilitiesLoaded;

    /// <summary>Tracks prior open state to refresh the live sheet and clear status banners on each open.</summary>
    private bool _wasOpen;

    /// <summary>Tracks the UI language used for the last render so live EN/FR switching refreshes the preview.</summary>
    private string? _lastLanguage;

    /// <summary>When <c>true</c>, embeds the annotated panoramic radiograph snapshot below the odontogram on Page 1.</summary>
    private bool _includeRadiograph = true;

    /// <summary>When <c>true</c>, embeds the unobstructed original panoramic radiograph directly underneath the annotated one on Page 1.</summary>
    private bool _includeUnannotatedRadiograph;

    /// <summary>When <c>true</c>, lists all 32 permanent FDI teeth; when <c>false</c>, lists only findings and edits.</summary>
    private bool _includeAllTeeth = true;

    /// <summary>Optional non-identifying note entered by the user for archiving or patient communication.</summary>
    private string _clinicianNote = string.Empty;

    /// <summary>Ephemeral patient family name printed on the summary sheet (never saved).</summary>
    private string _patientFamilyName = string.Empty;

    /// <summary>Ephemeral patient first name printed on the summary sheet (never saved).</summary>
    private string _patientFirstName = string.Empty;

    /// <summary>Ephemeral patient date of birth (<c>YYYY-MM-DD</c>) printed on the summary sheet (never saved).</summary>
    private string _patientDob = string.Empty;

    /// <summary>Ephemeral patient identification number printed on the summary sheet (never saved).</summary>
    private string _patientId = string.Empty;

    /// <summary>True while an async print, PDF save, share, or clipboard copy operation is executing.</summary>
    private bool _actionBusy;

    /// <summary>Current self-contained HTML/CSS/SVG summary markup rendered in preview and print root.</summary>
    private string _renderedHtml = string.Empty;

    /// <summary>Current plain-text summary matching the active options for clipboard copy.</summary>
    private string _plainTextSummary = string.Empty;

    /// <summary>Feedback banner message displayed after an export/print/copy action.</summary>
    private string? _statusMessage;

    /// <summary>True when <see cref="_statusMessage"/> reports an error rather than a success confirmation.</summary>
    private bool _statusIsError;

    /// <summary>True when the current <see cref="SummaryInput"/> contains a captured radiograph snapshot.</summary>
    private bool HasRadiographSnapshot => !string.IsNullOrWhiteSpace(SummaryInput?.RadiographDataUrl);

    /// <summary>
    /// Probes host PDF/share capabilities and builds fresh HTML/text summaries whenever the dialog opens.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        if (IsOpen && !_wasOpen)
        {
            _statusMessage = null;
            _statusIsError = false;
            _includeRadiograph = true;
            // Pre-fill ephemeral patient fields from temporary de-identification extraction (or clear if none).
            _patientFamilyName = InitialPatient?.FamilyName ?? string.Empty;
            _patientFirstName = InitialPatient?.FirstName ?? string.Empty;
            _patientDob = InitialPatient?.DateOfBirth ?? string.Empty;
            _patientId = InitialPatient?.PatientId ?? string.Empty;
            _lastLanguage = L.CurrentLanguage;
            RebuildReport();

            if (!_capabilitiesLoaded)
            {
                _capabilities = await ShareExportService.GetCapabilitiesAsync();
                _capabilitiesLoaded = true;
            }
        }
        else if (IsOpen && !string.Equals(_lastLanguage, L.CurrentLanguage, StringComparison.Ordinal))
        {
            _lastLanguage = L.CurrentLanguage;
            RebuildReport();
        }

        _wasOpen = IsOpen;
    }

    /// <summary>Toggles inclusion of the annotated panoramic radiograph snapshot and rebuilds the preview.</summary>
    /// <param name="e">Checkbox change event arguments.</param>
    private void OnIncludeRadiographChanged(ChangeEventArgs e)
    {
        _includeRadiograph = e.Value is bool b && b;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Toggles inclusion of the original unannotated panoramic radiograph underneath the annotated one.</summary>
    /// <param name="e">Checkbox change event arguments.</param>
    private void OnIncludeUnannotatedRadiographChanged(ChangeEventArgs e)
    {
        _includeUnannotatedRadiograph = e.Value is bool b && b;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Toggles between all 32 teeth and findings/modifications only and rebuilds the preview.</summary>
    /// <param name="e">Checkbox change event arguments.</param>
    private void OnIncludeAllTeethChanged(ChangeEventArgs e)
    {
        _includeAllTeeth = e.Value is bool b && b;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Updates the optional clinician note and refreshes the live preview.</summary>
    /// <param name="e">Text input event arguments.</param>
    private void OnClinicianNoteInput(ChangeEventArgs e)
    {
        _clinicianNote = e.Value?.ToString() ?? string.Empty;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Updates the ephemeral print-only patient family name and refreshes the preview.</summary>
    private void OnPatientFamilyNameInput(ChangeEventArgs e)
    {
        _patientFamilyName = e.Value?.ToString() ?? string.Empty;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Updates the ephemeral print-only patient first name and refreshes the preview.</summary>
    private void OnPatientFirstNameInput(ChangeEventArgs e)
    {
        _patientFirstName = e.Value?.ToString() ?? string.Empty;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Updates the ephemeral print-only patient date of birth and refreshes the preview.</summary>
    private void OnPatientDobChanged(ChangeEventArgs e)
    {
        _patientDob = e.Value?.ToString() ?? string.Empty;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Updates the ephemeral print-only patient identification number and refreshes the preview.</summary>
    private void OnPatientIdInput(ChangeEventArgs e)
    {
        _patientId = e.Value?.ToString() ?? string.Empty;
        _statusMessage = null;
        RebuildReport();
    }

    /// <summary>Clears all ephemeral patient identification fields from memory.</summary>
    private void ClearEphemeralPatientFields()
    {
        _patientFamilyName = string.Empty;
        _patientFirstName = string.Empty;
        _patientDob = string.Empty;
        _patientId = string.Empty;
    }

    /// <summary>Rebuilds both the printable HTML/SVG fragment and the plain-text clinical summary.</summary>
    private void RebuildReport()
    {
        if (SummaryInput is null)
        {
            _renderedHtml = string.Empty;
            _plainTextSummary = string.Empty;
            return;
        }

        var patient = new PatientIdentification(
            FamilyName: _patientFamilyName,
            FirstName: _patientFirstName,
            DateOfBirth: _patientDob,
            IdentificationNumber: _patientId);

        var options = new ClinicalSummaryOptions(
            IncludeRadiograph: _includeRadiograph && HasRadiographSnapshot,
            IncludeUnannotatedRadiograph: _includeUnannotatedRadiograph && HasRadiographSnapshot,
            IncludeAllTeeth: _includeAllTeeth,
            ClinicianNote: _clinicianNote,
            Patient: patient.HasAny ? patient : null);
        var labels = ClinicalSummaryLabels.FromLocalization(L);

        _renderedHtml = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(SummaryInput, options, labels);
        _plainTextSummary = ClinicalSummaryReportBuilder.BuildPlainTextSummary(SummaryInput, options, labels);
    }

    /// <summary>
    /// Mounts the summary sheet into <c>#dentalai-print-root</c> and triggers the system Print / Save-as-PDF
    /// dialog via <c>appInterop.printClinicalSummary</c> (supported on both WebAssembly and WinUI).
    /// </summary>
    private async Task PrintSummaryAsync()
    {
        if (string.IsNullOrEmpty(_renderedHtml))
        {
            return;
        }

        _actionBusy = true;
        _statusMessage = null;
        try
        {
            var ok = await JS.InvokeAsync<bool>("appInterop.printClinicalSummary", _renderedHtml);
            if (!ok)
            {
                _statusIsError = true;
                _statusMessage = L.Format("FhirExport_ErrorActionFailed", "Print dialog unavailable");
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordError(nameof(ClinicalSummaryDialog), "print_summary", ex);
            _statusIsError = true;
            _statusMessage = L.Format("FhirExport_ErrorActionFailed", ex.Message);
        }
        finally
        {
            _actionBusy = false;
        }
    }

    /// <summary>
    /// Mounts the A4 summary sheet, invokes WinUI WebView2 <c>PrintToPdfAsync</c> via native Save File picker,
    /// and unmounts the temporary print root cleanly afterward.
    /// </summary>
    private async Task SavePdfAsync()
    {
        if (!_capabilities.CanSavePdf || SummaryInput is null || string.IsNullOrEmpty(_renderedHtml))
        {
            return;
        }

        _actionBusy = true;
        _statusMessage = null;
        try
        {
            await JS.InvokeVoidAsync("appInterop.mountPrintSheet", _renderedHtml);
            var suggestedName = ClinicalSummaryReportBuilder.BuildSuggestedPdfFileName(SummaryInput.RadiographFileName);
            var result = await ShareExportService.SavePdfFromPrintRootAsync(suggestedName);

            if (result.Cancelled)
            {
                return;
            }

            if (result.Succeeded)
            {
                _statusIsError = false;
                _statusMessage = L.Format("SummaryReport_SavePdfSuccess", result.Detail ?? suggestedName);
            }
            else
            {
                _statusIsError = true;
                _statusMessage = L.Format("FhirExport_ErrorActionFailed", result.Detail ?? "PDF save failed");
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordError(nameof(ClinicalSummaryDialog), "save_pdf", ex);
            _statusIsError = true;
            _statusMessage = L.Format("FhirExport_ErrorActionFailed", ex.Message);
        }
        finally
        {
            try
            {
                await JS.InvokeVoidAsync("appInterop.unmountPrintSheet");
            }
            catch (JSException)
            {
                // Ignore cleanup error if runtime is tearing down.
            }

            _actionBusy = false;
        }
    }

    /// <summary>
    /// Mounts the A4 summary sheet, renders a temporary vector PDF via WinUI WebView2, and opens
    /// the native Windows Share sheet with the PDF attached.
    /// </summary>
    private async Task SharePdfAsync()
    {
        if (!_capabilities.CanSharePdf || SummaryInput is null || string.IsNullOrEmpty(_renderedHtml))
        {
            return;
        }

        _actionBusy = true;
        _statusMessage = null;
        try
        {
            await JS.InvokeVoidAsync("appInterop.mountPrintSheet", _renderedHtml);
            var suggestedName = ClinicalSummaryReportBuilder.BuildSuggestedPdfFileName(SummaryInput.RadiographFileName);
            var result = await ShareExportService.SharePdfFromPrintRootAsync(suggestedName, L["SummaryReport_DialogTitle"]);

            if (result.Cancelled)
            {
                return;
            }

            if (result.Succeeded)
            {
                _statusIsError = false;
                _statusMessage = L["SummaryReport_SharePdfSuccess"];
            }
            else
            {
                _statusIsError = true;
                _statusMessage = L.Format("FhirExport_ErrorActionFailed", result.Detail ?? "PDF share failed");
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordError(nameof(ClinicalSummaryDialog), "share_pdf", ex);
            _statusIsError = true;
            _statusMessage = L.Format("FhirExport_ErrorActionFailed", ex.Message);
        }
        finally
        {
            try
            {
                await JS.InvokeVoidAsync("appInterop.unmountPrintSheet");
            }
            catch (JSException)
            {
                // Ignore cleanup error if runtime is tearing down.
            }

            _actionBusy = false;
        }
    }

    /// <summary>Copies the structured plain-text clinical summary to the system clipboard.</summary>
    private async Task CopyTextSummaryAsync()
    {
        _actionBusy = true;
        _statusMessage = null;
        try
        {
            var result = await ShareExportService.CopyToClipboardAsync(_plainTextSummary);
            if (result.Succeeded)
            {
                _statusIsError = false;
                _statusMessage = L["SummaryReport_CopiedTextSuccess"];
            }
            else
            {
                _statusIsError = true;
                _statusMessage = L.Format("FhirExport_ErrorActionFailed", result.Detail ?? "Clipboard unavailable");
            }
        }
        finally
        {
            _actionBusy = false;
        }
    }

    /// <summary>Dismisses the dialog via <see cref="OnClose"/>, clears ephemeral patient fields, and ensures any temporary print root is unmounted.</summary>
    private async Task CloseAsync()
    {
        ClearEphemeralPatientFields();
        try
        {
            await JS.InvokeVoidAsync("appInterop.unmountPrintSheet");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(ClinicalSummaryDialog), "unmount_print_sheet", ex);
            // Ignore cleanup errors if the JS runtime is unavailable.
        }

        await OnClose.InvokeAsync();
    }

    /// <summary>Dismisses the dialog when the user presses Escape.</summary>
    /// <param name="e">Keyboard event arguments.</param>
    private Task OnDialogKeyDown(KeyboardEventArgs e) =>
        string.Equals(e.Key, "Escape", StringComparison.Ordinal) ? CloseAsync() : Task.CompletedTask;
}
