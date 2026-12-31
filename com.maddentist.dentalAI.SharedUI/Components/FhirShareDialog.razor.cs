using System.Text;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Material 3 Share &amp; Export modal dialog presenting DentalAI's odontogram findings as a
/// standardized HL7 FHIR R4 JSON <c>Bundle</c>. Adapts its available sharing targets to the active
/// host platform (Clipboard everywhere, Save as File on WinUI desktop only, and native OS/Web Share
/// when supported) and explains the HL7 FHIR JSON standard with a link to <c>hl7.org/fhir/</c>.
/// </summary>
public partial class FhirShareDialog
{
    /// <summary>Controls whether the modal dialog is visible.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>Analysis snapshot to serialize into HL7 FHIR R4 JSON.</summary>
    [Parameter]
    public FhirExportInput? ExportInput { get; set; }

    /// <summary>Callback invoked when the user closes the dialog.</summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>Host-probed sharing capabilities (clipboard, WinUI file save, native OS/browser share).</summary>
    private ShareExportCapabilities _capabilities = new(CanCopyToClipboard: true, CanSaveToFile: false, CanNativeShare: false);

    /// <summary>Tracks whether capabilities have already been probed for the current host session.</summary>
    private bool _capabilitiesLoaded;

    /// <summary>Tracks previous open state to rebuild fresh JSON and clear banners on each dialog open.</summary>
    private bool _wasOpen;

    /// <summary>Whether 2D bounding box and segmentation contour polygons are included in the FHIR Bundle.</summary>
    private bool _includeGeometry = true;

    /// <summary>Whether absent/missing permanent teeth are included as FHIR Observations.</summary>
    private bool _includeAbsentTeeth = true;

    /// <summary>Controls visibility of the collapsible formatted FHIR JSON preview block.</summary>
    private bool _showPreview;

    /// <summary>True while an asynchronous copy, save, or native share operation is in flight.</summary>
    private bool _actionBusy;

    /// <summary>Current serialized HL7 FHIR R4 JSON payload matching the active options.</summary>
    private string _generatedJson = string.Empty;

    /// <summary>Number of tooth Observations included in <see cref="_generatedJson"/>.</summary>
    private int _includedToothCount;

    /// <summary>UTF-8 size of <see cref="_generatedJson"/> in kilobytes.</summary>
    private double _payloadSizeKb;

    /// <summary>Feedback banner text shown after copy, save, or share actions.</summary>
    private string? _statusMessage;

    /// <summary>True when <see cref="_statusMessage"/> represents an error rather than a success confirmation.</summary>
    private bool _statusIsError;

    /// <summary>
    /// Probes platform share capabilities and regenerates the HL7 FHIR JSON payload whenever the dialog opens.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        if (IsOpen && !_wasOpen)
        {
            _statusMessage = null;
            _statusIsError = false;
            _showPreview = false;
            RebuildPayload();

            if (!_capabilitiesLoaded)
            {
                _capabilities = await ShareExportService.GetCapabilitiesAsync();
                _capabilitiesLoaded = true;
            }
        }

        _wasOpen = IsOpen;
    }

    /// <summary>Toggles inclusion of 2D contour/bounding-box coordinates and regenerates the FHIR payload.</summary>
    /// <param name="e">Checkbox change event arguments.</param>
    private void OnIncludeGeometryChanged(ChangeEventArgs e)
    {
        _includeGeometry = e.Value is bool b && b;
        _statusMessage = null;
        RebuildPayload();
    }

    /// <summary>Toggles inclusion of absent teeth Observations and regenerates the FHIR payload.</summary>
    /// <param name="e">Checkbox change event arguments.</param>
    private void OnIncludeAbsentChanged(ChangeEventArgs e)
    {
        _includeAbsentTeeth = e.Value is bool b && b;
        _statusMessage = null;
        RebuildPayload();
    }

    /// <summary>Toggles the collapsible formatted JSON preview pane.</summary>
    private void TogglePreview() => _showPreview = !_showPreview;

    /// <summary>Re-serializes <see cref="ExportInput"/> into pretty-printed HL7 FHIR R4 JSON and updates size metrics.</summary>
    private void RebuildPayload()
    {
        if (ExportInput is null)
        {
            _generatedJson = string.Empty;
            _includedToothCount = 0;
            _payloadSizeKb = 0;
            return;
        }

        var options = new FhirExportOptions(
            IncludeGeometry: _includeGeometry,
            IncludeAbsentTeeth: _includeAbsentTeeth);

        _generatedJson = FhirDentalExporter.BuildBundleJson(ExportInput, options);
        _includedToothCount = ExportInput.Teeth.Count(t => _includeAbsentTeeth || t.IsPresent);
        _payloadSizeKb = Encoding.UTF8.GetByteCount(_generatedJson) / 1024.0;
    }

    /// <summary>Copies the generated HL7 FHIR JSON payload to the system clipboard.</summary>
    private async Task CopyToClipboardAsync()
    {
        _actionBusy = true;
        _statusMessage = null;
        try
        {
            var result = await ShareExportService.CopyToClipboardAsync(_generatedJson);
            if (result.Succeeded)
            {
                _statusIsError = false;
                _statusMessage = L["FhirExport_CopiedSuccess"];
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

    /// <summary>Opens the native Windows Save File dialog (WinUI only) to persist the FHIR JSON file.</summary>
    private async Task SaveToFileAsync()
    {
        if (!_capabilities.CanSaveToFile || ExportInput is null)
        {
            return;
        }

        _actionBusy = true;
        _statusMessage = null;
        try
        {
            var suggestedName = FhirDentalExporter.BuildSuggestedFileName(ExportInput.RadiographFileName);
            var result = await ShareExportService.SaveToFileAsync(_generatedJson, suggestedName);

            if (result.Cancelled)
            {
                return;
            }

            if (result.Succeeded)
            {
                _statusIsError = false;
                _statusMessage = L.Format("FhirExport_SaveSuccess", result.Detail ?? suggestedName);
            }
            else
            {
                _statusIsError = true;
                _statusMessage = L.Format("FhirExport_ErrorActionFailed", result.Detail ?? "Save failed");
            }
        }
        finally
        {
            _actionBusy = false;
        }
    }

    /// <summary>Opens the native Windows Share flyout or browser Web Share API sheet with the FHIR payload.</summary>
    private async Task ShareNativelyAsync()
    {
        if (!_capabilities.CanNativeShare || ExportInput is null)
        {
            return;
        }

        _actionBusy = true;
        _statusMessage = null;
        try
        {
            var suggestedName = FhirDentalExporter.BuildSuggestedFileName(ExportInput.RadiographFileName);
            var result = await ShareExportService.ShareNativelyAsync(
                _generatedJson,
                suggestedName,
                L["FhirExport_DialogTitle"]);

            if (result.Cancelled)
            {
                return;
            }

            if (result.Succeeded)
            {
                _statusIsError = false;
                _statusMessage = L["FhirExport_NativeShareSuccess"];
            }
            else
            {
                _statusIsError = true;
                _statusMessage = L.Format("FhirExport_ErrorActionFailed", result.Detail ?? "Share failed");
            }
        }
        finally
        {
            _actionBusy = false;
        }
    }

    /// <summary>Dismisses the dialog via <see cref="OnClose"/>.</summary>
    private Task CloseAsync() => OnClose.InvokeAsync();

    /// <summary>Dismisses the dialog when the user presses Escape.</summary>
    /// <param name="e">Keyboard event arguments.</param>
    private Task OnDialogKeyDown(KeyboardEventArgs e) =>
        string.Equals(e.Key, "Escape", StringComparison.Ordinal) ? CloseAsync() : Task.CompletedTask;
}
