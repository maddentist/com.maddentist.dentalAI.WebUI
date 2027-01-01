using System.Globalization;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Result returned when the clinician applies de-identification inside <see cref="PhiDeidentificationDialog"/>.
/// </summary>
/// <param name="Mode">Chosen removal strategy (black-box redaction vs. outer margin crop).</param>
/// <param name="SelectedBoxes">Redaction rectangles in native pre-crop pixel coordinates.</param>
/// <param name="CropBounds">Safe margin crop bounds when <see cref="Mode"/> is <see cref="DeidentificationMode.CropMargins"/>; otherwise <c>null</c>.</param>
/// <param name="TemporaryPatient">Ephemeral patient info kept in RAM only for this session's Clinical Summary Report, or <c>null</c> if cleared.</param>
public sealed record PhiDeidentificationDecision(
    DeidentificationMode Mode,
    IReadOnlyList<PhiRegionBox> SelectedBoxes,
    CropBounds? CropBounds,
    EphemeralPatientInfo? TemporaryPatient);

/// <summary>
/// Material 3 modal dialog letting clinicians review offline OCR-detected burned-in patient text,
/// confirm temporarily extracted patient details for the Clinical Summary Report, toggle or draw
/// custom redaction boxes, and choose between black-box redaction or safe outer-margin cropping.
/// </summary>
public partial class PhiDeidentificationDialog
{
    /// <summary>Controls visibility of the modal dialog.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>Preview data URL of the currently loaded radiograph.</summary>
    [Parameter]
    public string? PreviewDataUrl { get; set; }

    /// <summary>Native pixel width of the loaded radiograph.</summary>
    [Parameter]
    public int ImageWidth { get; set; }

    /// <summary>Native pixel height of the loaded radiograph.</summary>
    [Parameter]
    public int ImageHeight { get; set; }

    /// <summary>Initial OCR-detected perimeter regions passed in when the dialog opens.</summary>
    [Parameter]
    public IReadOnlyList<PhiRegionBox> InitialRegions { get; set; } = [];

    /// <summary>Initial ephemeral patient details parsed from OCR and/or embedded file metadata.</summary>
    [Parameter]
    public EphemeralPatientInfo? InitialPatient { get; set; }

    /// <summary>Embedded PNG/JPEG file metadata lines detected in the source radiograph.</summary>
    [Parameter]
    public IReadOnlyList<string> MetadataEntries { get; set; } = [];

    /// <summary>Callback invoked when the user confirms applying de-identification.</summary>
    [Parameter]
    public EventCallback<PhiDeidentificationDecision> OnApply { get; set; }

    /// <summary>Callback invoked when the user skips de-identification and keeps the original image.</summary>
    [Parameter]
    public EventCallback<EphemeralPatientInfo?> OnSkip { get; set; }

    /// <summary>DTO returned by <c>phiDeidInterop.getElementRect</c> for pointer-to-pixel mapping.</summary>
    private sealed record ElementRectDto(double Left, double Top, double Width, double Height);

    /// <summary>Mutable working list of detected + manually drawn redaction regions.</summary>
    private readonly List<PhiRegionBox> _regions = [];

    /// <summary>Element reference to the interactive preview container for pointer coordinate conversion.</summary>
    private ElementReference _stageRef;

    /// <summary>Element reference to the live result preview canvas rendered directly from the active radiograph.</summary>
    private ElementReference _resultPreviewCanvas;

    /// <summary>Last rendered signature for the live result preview canvas to avoid redundant JS redraws.</summary>
    private string? _lastResultPreviewSignature;

    /// <summary>Tracks prior open state so parameters initialize working state once per dialog open.</summary>
    private bool _wasOpen;

    /// <summary>Currently selected removal strategy (defaults to black-box redaction).</summary>
    private DeidentificationMode _mode = DeidentificationMode.RedactBlackBoxes;

    /// <summary>When <c>true</c>, extracted/edited patient fields are forwarded to the report for this session only.</summary>
    private bool _keepForReport = true;

    /// <summary>Ephemeral family name editable by the clinician (never saved).</summary>
    private string _familyName = string.Empty;

    /// <summary>Ephemeral first name editable by the clinician (never saved).</summary>
    private string _firstName = string.Empty;

    /// <summary>Ephemeral ISO date of birth editable by the clinician (never saved).</summary>
    private string _dob = string.Empty;

    /// <summary>Ephemeral patient ID editable by the clinician (never saved).</summary>
    private string _patientId = string.Empty;

    /// <summary>True while applying canvas redaction/cropping asynchronously.</summary>
    private bool _applying;

    /// <summary>True while the user is actively dragging a manual redaction rectangle on the preview.</summary>
    private bool _isDrawing;

    /// <summary>Cached bounding client rect captured on pointer down for accurate drag math.</summary>
    private ElementRectDto? _stageRect;

    /// <summary>In-progress manual redaction box coordinates while dragging.</summary>
    private PhiRegionBox? _draftBox;

    /// <summary>Monotonic counter generating unique IDs for manually drawn redaction rectangles.</summary>
    private int _manualBoxCounter;

    /// <summary>Initializes working region list and ephemeral patient fields whenever the dialog opens.</summary>
    protected override void OnParametersSet()
    {
        if (IsOpen && !_wasOpen)
        {
            _regions.Clear();
            if (InitialRegions is not null)
            {
                _regions.AddRange(InitialRegions);
            }

            _familyName = InitialPatient?.FamilyName ?? string.Empty;
            _firstName = InitialPatient?.FirstName ?? string.Empty;
            _dob = InitialPatient?.DateOfBirth ?? string.Empty;
            _patientId = InitialPatient?.PatientId ?? string.Empty;
            _keepForReport = true;
            _mode = DeidentificationMode.RedactBlackBoxes;
            _applying = false;
            _isDrawing = false;
            _draftBox = null;
            _lastResultPreviewSignature = null;
        }

        _wasOpen = IsOpen;
    }

    /// <summary>
    /// Redraws the live result preview canvas directly from the active radiograph canvas whenever
    /// the dialog opens or the selected boxes / removal mode / crop bounds change.
    /// </summary>
    /// <param name="firstRender">True on initial component render.</param>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!IsOpen || ImageWidth <= 0 || ImageHeight <= 0)
        {
            _lastResultPreviewSignature = null;
            return;
        }

        var selectedBoxes = _regions.Where(r => r.IsSelected).ToList();
        var cropBounds = _mode == DeidentificationMode.CropMargins
            ? RadiographPhiDetector.ComputeSuggestedMarginCrop(ImageWidth, ImageHeight, _regions)
            : null;
        var effectiveMode = cropBounds is not null
            ? DeidentificationMode.CropMargins
            : DeidentificationMode.RedactBlackBoxes;

        var sig = BuildResultPreviewSignature(effectiveMode, selectedBoxes, cropBounds);
        if (string.Equals(sig, _lastResultPreviewSignature, StringComparison.Ordinal))
        {
            return;
        }

        var boxesPayload = selectedBoxes
            .Select(b => new { x1 = b.X1, y1 = b.Y1, x2 = b.X2, y2 = b.Y2 })
            .ToArray();
        object? cropPayload = cropBounds is { } cb
            ? new { left = cb.Left, top = cb.Top, right = cb.Right, bottom = cb.Bottom }
            : null;

        try
        {
            await JS.InvokeAsync<bool>(
                "phiDeidInterop.renderResultPreview",
                _resultPreviewCanvas,
                boxesPayload,
                cropPayload);
            _lastResultPreviewSignature = sig;
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(PhiDeidentificationDialog), "render_result_preview", ex);
            // Ignore transient interop failures while the modal or canvas is tearing down.
        }
    }

    /// <summary>Formats a double coordinate using invariant culture for SVG attributes.</summary>
    private static string F(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Builds a deterministic signature describing the current live result preview state.</summary>
    private string BuildResultPreviewSignature(
        DeidentificationMode mode,
        IReadOnlyList<PhiRegionBox> selectedBoxes,
        CropBounds? crop)
    {
        var cropKey = crop is { } cb ? $"{cb.Left},{cb.Top},{cb.Right},{cb.Bottom}" : "none";
        var boxesKey = string.Join(";", selectedBoxes.Select(b =>
            string.Create(CultureInfo.InvariantCulture, $"{b.X1:0.#},{b.Y1:0.#},{b.X2:0.#},{b.Y2:0.#}")));
        return $"{ImageWidth}x{ImageHeight}|{mode}|{cropKey}|{boxesKey}";
    }

    /// <summary>Toggles whether a detected or manual region will be redacted/cropped.</summary>
    private void ToggleRegion(string id)
    {
        var idx = _regions.FindIndex(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        if (idx >= 0)
        {
            _regions[idx] = _regions[idx] with { IsSelected = !_regions[idx].IsSelected };
        }
    }

    /// <summary>Selects or unselects every region in the list at once.</summary>
    private void SetAllSelected(bool selected)
    {
        for (var i = 0; i < _regions.Count; i++)
        {
            _regions[i] = _regions[i] with { IsSelected = selected };
        }
    }

    /// <summary>Removes the most recently drawn manual redaction box.</summary>
    private void UndoLastManualBox()
    {
        var idx = _regions.FindLastIndex(r => r.IsManual);
        if (idx >= 0)
        {
            _regions.RemoveAt(idx);
        }
    }

    /// <summary>Starts drawing a manual redaction box at the pointer's native radiograph coordinates.</summary>
    private async Task OnStagePointerDownAsync(PointerEventArgs e)
    {
        if (e.Button != 0 || ImageWidth <= 0 || ImageHeight <= 0)
        {
            return;
        }

        try
        {
            _stageRect = await JS.InvokeAsync<ElementRectDto?>("phiDeidInterop.getElementRect", _stageRef);
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(PhiDeidentificationDialog), "get_stage_rect", ex);
            _stageRect = null;
        }

        if (_stageRect is null || _stageRect.Width <= 1 || _stageRect.Height <= 1)
        {
            return;
        }

        var (ix, iy) = MapClientToImage(e.ClientX, e.ClientY, _stageRect);
        _isDrawing = true;
        _manualBoxCounter++;
        _draftBox = new PhiRegionBox(
            Id: $"manual-{_manualBoxCounter}",
            X1: ix,
            Y1: iy,
            X2: ix,
            Y2: iy,
            Text: string.Empty,
            Confidence: 100,
            Kind: PhiRegionKind.ManualRedaction,
            IsSelected: true,
            IsManual: true);
    }

    /// <summary>Updates the in-progress manual redaction rectangle as the user drags.</summary>
    private void OnStagePointerMove(PointerEventArgs e)
    {
        if (!_isDrawing || _draftBox is null || _stageRect is null)
        {
            return;
        }

        var (ix, iy) = MapClientToImage(e.ClientX, e.ClientY, _stageRect);
        _draftBox = _draftBox with { X2 = ix, Y2 = iy };
    }

    /// <summary>Commits the manually drawn redaction box if it spans a meaningful area (at least 10x8 native px).</summary>
    private void OnStagePointerUp(PointerEventArgs _)
    {
        if (!_isDrawing)
        {
            return;
        }

        _isDrawing = false;
        if (_draftBox is { } finalized)
        {
            var x1 = Math.Min(finalized.X1, finalized.X2);
            var y1 = Math.Min(finalized.Y1, finalized.Y2);
            var x2 = Math.Max(finalized.X1, finalized.X2);
            var y2 = Math.Max(finalized.Y1, finalized.Y2);
            if (x2 - x1 >= 10 && y2 - y1 >= 8)
            {
                _regions.Add(finalized with { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 });
            }
        }

        _draftBox = null;
    }

    /// <summary>Maps viewport pointer coordinates onto clamped native radiograph pixel coordinates.</summary>
    private (double X, double Y) MapClientToImage(double clientX, double clientY, ElementRectDto rect)
    {
        var nx = Math.Clamp((clientX - rect.Left) / rect.Width, 0.0, 1.0);
        var ny = Math.Clamp((clientY - rect.Top) / rect.Height, 0.0, 1.0);
        return (Math.Round(nx * ImageWidth, 1), Math.Round(ny * ImageHeight, 1));
    }

    /// <summary>Builds the ephemeral patient info snapshot when the user opted to keep it for the report.</summary>
    private EphemeralPatientInfo? BuildTemporaryPatient()
    {
        if (!_keepForReport)
        {
            return null;
        }

        var info = new EphemeralPatientInfo(
            string.IsNullOrWhiteSpace(_familyName) ? null : _familyName.Trim(),
            string.IsNullOrWhiteSpace(_firstName) ? null : _firstName.Trim(),
            string.IsNullOrWhiteSpace(_dob) ? null : _dob.Trim(),
            string.IsNullOrWhiteSpace(_patientId) ? null : _patientId.Trim());

        return info.HasAnyField ? info : null;
    }

    /// <summary>Invokes <see cref="OnApply"/> with the finalized mode, selected boxes, crop bounds, and ephemeral patient info.</summary>
    private async Task ApplyAsync()
    {
        if (_applying)
        {
            return;
        }

        _applying = true;
        try
        {
            var selectedBoxes = _regions.Where(r => r.IsSelected).ToList();
            var cropBounds = _mode == DeidentificationMode.CropMargins
                ? RadiographPhiDetector.ComputeSuggestedMarginCrop(ImageWidth, ImageHeight, _regions)
                : null;
            var effectiveMode = cropBounds is not null
                ? DeidentificationMode.CropMargins
                : DeidentificationMode.RedactBlackBoxes;

            var decision = new PhiDeidentificationDecision(
                Mode: effectiveMode,
                SelectedBoxes: selectedBoxes,
                CropBounds: cropBounds,
                TemporaryPatient: BuildTemporaryPatient());

            await OnApply.InvokeAsync(decision);
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>Closes the dialog without modifying the radiograph pixels, optionally keeping temporary patient details.</summary>
    private Task SkipAsync() =>
        _applying ? Task.CompletedTask : OnSkip.InvokeAsync(BuildTemporaryPatient());

    /// <summary>Handles Escape key dismissal.</summary>
    private async Task OnDialogKeyDown(KeyboardEventArgs e)
    {
        if (string.Equals(e.Key, "Escape", StringComparison.Ordinal) && !_applying)
        {
            await SkipAsync();
        }
    }
}
