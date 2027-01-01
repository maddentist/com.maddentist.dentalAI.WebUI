using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using com.maddentist.dentalAI.SharedUI.Components;
using com.maddentist.dentalAI.SharedUI.Generated;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Pages
{
    /// <summary>
    /// Code-behind for the main DentalAI panoramic radiograph analysis workspace (<c>Home.razor</c>).
    /// Coordinates UI state, ONNX model preloading, radiograph loading &amp; SHA-256 identification,
    /// SVG overlay rendering, fullscreen Editor Mode, JS contour-drawing lifecycle, and per-study
    /// persistence. Pure clinical editing and anatomical zoom/interpolation math are delegated to
    /// <see cref="DentalChartEditor"/> and <see cref="ToothAnatomyEstimator"/>.
    /// </summary>
    public partial class Home
    {
        /// <summary>Structured logger feeding Visual Studio Output Window (Debug) and the centralized telemetry sink.</summary>
        [Inject]
        private ILogger<Home> Logger { get; set; } = default!;

        /// <summary>Opt-in anonymous telemetry client (zero outbound traffic unless explicitly enabled).</summary>
        [Inject]
        private IRemoteTelemetryClient RemoteTelemetry { get; set; } = default!;

        /// <summary>Upper-right quadrant (Q1) displayed patient-facing from posterior (18) to midline (11).</summary>
        private static readonly string[] Q1FdiOrder = ["18", "17", "16", "15", "14", "13", "12", "11"];

        /// <summary>Upper-left quadrant (Q2) displayed patient-facing from midline (21) to posterior (28).</summary>
        private static readonly string[] Q2FdiOrder = ["21", "22", "23", "24", "25", "26", "27", "28"];

        /// <summary>Lower-right quadrant (Q4) displayed patient-facing from posterior (48) to midline (41).</summary>
        private static readonly string[] Q4FdiOrder = ["48", "47", "46", "45", "44", "43", "42", "41"];

        /// <summary>Lower-left quadrant (Q3) displayed patient-facing from midline (31) to posterior (38).</summary>
        private static readonly string[] Q3FdiOrder = ["31", "32", "33", "34", "35", "36", "37", "38"];

        /// <summary>Canonical clinical display order of the 4 pathology toggle chips in Editor Mode.</summary>
        private static readonly PathologyKind[] AllPathologies =
        [
            PathologyKind.Caries,
            PathologyKind.DeepCaries,
            PathologyKind.PeriapicalLesion,
            PathologyKind.Impacted
        ];

        /// <summary>
        /// Cascaded from <c>MainLayout.razor</c>; gates both the zero-overflow fullscreen CSS layout
        /// and access to Editor Mode (which automatically closes when fullscreen is exited).
        /// </summary>
        [CascadingParameter(Name = "IsFullscreen")]
        public bool IsFullscreen { get; set; }

        /// <summary>Reference to the hidden HTML <c>&lt;input type="file"&gt;</c> used on WebAssembly single-file fallback.</summary>
        private ElementReference _fileInput;

        /// <summary>Reference to the HTML <c>&lt;canvas&gt;</c> displaying the panoramic radiograph at native resolution.</summary>
        private ElementReference _canvas;

        /// <summary>Reference to the overlay <c>&lt;svg&gt;</c> bound to <c>contourDrawInterop.js</c> while tracing a tooth contour.</summary>
        private ElementReference _drawSvg;

        /// <summary>Managed callback reference passed to <c>contourDrawInterop.js</c> for drawing lifecycle events.</summary>
        private DotNetObjectReference<Home>? _dotNetRef;

        /// <summary>Disposable JS handle for the active contour-drawing session, or <c>null</c> when not drawing.</summary>
        private IJSObjectReference? _drawSession;

        /// <summary>Prevents concurrent <c>OnAfterRenderAsync</c> passes from attaching duplicate JS drawing sessions.</summary>
        private bool _drawSessionAttaching;

        /// <summary>Set to true in <see cref="DisposeAsync"/> so late async callbacks exit without touching disposed state.</summary>
        private bool _disposed;

        /// <summary>True once a radiograph image has been successfully decoded and painted onto <see cref="_canvas"/>.</summary>
        private bool _imageLoaded;

        /// <summary>Natural width in pixels of the currently loaded radiograph (used as the SVG <c>viewBox</c> width).</summary>
        private int _imageWidth;

        /// <summary>Natural height in pixels of the currently loaded radiograph (used as the SVG <c>viewBox</c> height).</summary>
        private int _imageHeight;

        /// <summary>Lowercase SHA-256 hex digest of the active radiograph bytes, used as the persistence key.</summary>
        private string? _currentImageHash;

        /// <summary>Display filename of the active radiograph (stored in <see cref="RadiographRecord"/> for the Pending dialog).</summary>
        private string? _currentFileName;

        /// <summary>Host source path of the active radiograph (absolute path on WinUI, root-relative path on Web).</summary>
        private string? _currentSourcePath;

        /// <summary>True while models are loading, an image is decoding, or ONNX inference is running.</summary>
        private bool _busy;

        /// <summary>Reference to the Share dropdown trigger button used for viewport-clamped menu placement.</summary>
        private ElementReference _shareTriggerBtn;

        /// <summary>Controls visibility of the unified Share rolldown menu in the toolbar.</summary>
        private bool _shareMenuOpen;

        /// <summary>Viewport-clamped fixed CSS position for the open Share rolldown menu panel.</summary>
        private DropdownPosition? _shareMenuPosition;

        /// <summary>DTO returned by <c>appInterop.measureDropdownPosition</c>.</summary>
        private sealed record DropdownPosition(int Left, int Top, int Width);

        /// <summary>Inline fixed positioning style keeping the Share rolldown strictly inside viewport bounds.</summary>
        private string ShareMenuPanelStyle => _shareMenuPosition is { } pos
            ? string.Create(CultureInfo.InvariantCulture, $"top:{pos.Top}px;left:{pos.Left}px;width:{pos.Width}px;")
            : string.Empty;

        /// <summary>Controls visibility of the HL7 FHIR R4/R5 Export &amp; Share modal dialog.</summary>
        private bool _fhirShareOpen;

        /// <summary>Latest analysis snapshot passed to <c>FhirShareDialog</c> when opened.</summary>
        private FhirExportInput? _fhirExportInput;

        /// <summary>Controls visibility of the Printable / PDF Clinical Summary Sheet dialog.</summary>
        private bool _clinicalSummaryOpen;

        /// <summary>Latest analysis and canvas snapshot passed to <c>ClinicalSummaryDialog</c> when opened.</summary>
        private ClinicalSummaryInput? _clinicalSummaryInput;

        /// <summary>Controls visibility of the offline Radiograph PHI De-identification &amp; Review dialog.</summary>
        private bool _phiDialogOpen;

        /// <summary>Compact preview snapshot passed into <c>PhiDeidentificationDialog</c>.</summary>
        private string? _phiPreviewDataUrl;

        /// <summary>OCR-detected perimeter text regions discovered on the active radiograph.</summary>
        private IReadOnlyList<PhiRegionBox> _phiDetectedRegions = [];

        /// <summary>Embedded PNG/JPEG file metadata lines discovered on the active radiograph.</summary>
        private IReadOnlyList<string> _phiMetadataEntries = [];

        /// <summary>
        /// Ephemeral patient information temporarily extracted from the active radiograph for
        /// single-session Clinical Summary Report pre-fill (held strictly in RAM; never saved).
        /// </summary>
        private EphemeralPatientInfo? _ephemeralPatient;

        /// <summary>True once the active radiograph has been redacted/cropped and stripped of metadata.</summary>
        private bool _isDeidentified;

        /// <summary>
        /// True when the clinician explicitly dismissed the unresolved-PHI warning as an OCR false positive
        /// for the active radiograph (resets automatically whenever a new radiograph is loaded or re-scanned).
        /// </summary>
        private bool _phiWarningDismissed;

        /// <summary>DTO matching a single OCR line returned by <c>phiDeidInterop.scanPerimeterText</c>.</summary>
        private sealed record JsOcrLine(double X1, double Y1, double X2, double Y2, string Text, double Confidence);

        /// <summary>DTO returned by <c>phiDeidInterop.scanPerimeterText</c>.</summary>
        private sealed record JsPhiScanOutcome(bool Available, List<JsOcrLine>? Lines, string? Error);

        /// <summary>DTO returned by <c>phiDeidInterop.applyDeidentificationToCanvas</c>.</summary>
        private sealed record JsDeidApplyResult(int Width, int Height, string ContentHash);

        /// <summary>Localized progress message displayed inside the foreground Material 3 busy pill.</summary>
        private string? _busyMessage;

        /// <summary>Localized error message displayed in the workspace alert banner, if any.</summary>
        private string? _errorMessage;

        /// <summary>Active tooth status filter chip (All, Pathology, Sound, Absent).</summary>
        private ToothFilter _filter = ToothFilter.All;

        /// <summary>Currently selected FDI tooth code (e.g., <c>"46"</c>), or <c>null</c> when no tooth is selected.</summary>
        private string? _selectedFdi;

        /// <summary>True when the user has toggled fullscreen Editor Mode on.</summary>
        private bool _isEditMode;

        /// <summary>True when automatic tooth zoom is enabled inside Editor Mode (toggleable via the floating zoom pill).</summary>
        private bool _editorZoomEnabled = true;

        /// <summary>Temporarily hides contour and bounding box while editing a tooth; auto-resets when changing tooth.</summary>
        private bool _hideEditingOverlay;

        /// <summary>True while the interactive JS contour-drawing overlay is active for adding or redrawing a tooth.</summary>
        private bool _isDrawingContour;

        /// <summary>Explicit FDI slot targeted by the current drawing session, or <c>null</c> to infer from contour position.</summary>
        private string? _drawingTargetFdi;

        /// <summary>FDI slot used to aim the initial anatomical zoom when clicking Add tooth without a pre-selected FDI.</summary>
        private string? _drawingZoomFdi;

        /// <summary>Current number of draft polygon vertices in the JS drawing session (drives Undo/Finish button states).</summary>
        private int _draftPointCount;

        /// <summary>User toggle controlling whether tooth segmentation polygons are visible on the SVG overlay.</summary>
        private bool _showContours = true;

        /// <summary>User toggle controlling whether axis-aligned bounding boxes are visible on the SVG overlay.</summary>
        private bool _showBoxes = true;

        /// <summary>User toggle controlling whether FDI label badges are visible on the SVG overlay.</summary>
        private bool _showLabels = true;

        /// <summary>User toggle controlling whether Tier 3 Grad-CAM lesion activation heatmaps are visible on the SVG overlay.</summary>
        private bool _showHeatmaps = true;

        /// <summary>Controls visibility of the Material 3 <c>RadiographBrowserDialog</c>.</summary>
        private bool _browserOpen;

        /// <summary>Controls visibility of the Material 3 <c>ModelInfoDialog</c>.</summary>
        private bool _modelInfoOpen;

        /// <summary>Cached model training metadata and validation evaluation reports loaded from <c>wwwroot/models/</c>.</summary>
        private ModelBundleInfo? _modelInfo;

        /// <summary>Baseline unmodified 32-tooth AI inference results used for diffing and Reset operations.</summary>
        private IReadOnlyList<ToothResult> _originalResults = [];

        /// <summary>O(1) lookup dictionary indexing <see cref="_originalResults"/> by FDI code.</summary>
        private Dictionary<string, ToothResult> _originalResultsByFdi = [];

        /// <summary>Active 32-tooth chart (AI inference plus any restored or newly applied clinician edits).</summary>
        private IReadOnlyList<ToothResult> _results = [];

        /// <summary>O(1) lookup dictionary indexing <see cref="_results"/> by FDI code.</summary>
        private Dictionary<string, ToothResult> _resultsByFdi = [];

        /// <summary>True once both ONNX models have finished loading in <c>InferenceService</c>.</summary>
        private bool _modelsLoaded => InferenceService.IsLoaded;

        /// <summary>True whenever the full-page grayed-out busy scrim should block user interaction.</summary>
        private bool IsPageBusy => _busy || (!_modelsLoaded && string.IsNullOrEmpty(_errorMessage));

        /// <summary>
        /// Current unresolved patient-identifying findings on the active radiograph (returns
        /// <see cref="UnresolvedPhiSummary.None"/> once resolved or dismissed as a false positive).
        /// </summary>
        private UnresolvedPhiSummary UnresolvedPhi =>
            _phiWarningDismissed
                ? UnresolvedPhiSummary.None
                : RadiographPhiDetector.EvaluateUnresolvedPhi(_phiDetectedRegions, _phiMetadataEntries);

        /// <summary>True when the loaded radiograph still has unresolved patient-identifying text or metadata.</summary>
        private bool HasUnresolvedPhi => _imageLoaded && UnresolvedPhi.HasUnresolvedPhi;

        /// <summary>
        /// True when the persistent unresolved-PHI warning banner should appear above the radiograph
        /// (shown only after the review dialog is closed/skipped while patient-identifying data remains unresolved).
        /// </summary>
        private bool ShowPhiWarningBanner => HasUnresolvedPhi && !_phiDialogOpen;

        /// <summary>True while Editor Mode is disabled due to unresolved patient-identifying data.</summary>
        private bool IsEditorLockedByPhi => HasUnresolvedPhi;

        /// <summary>True only when fullscreen is active, edit mode is toggled on, chart results exist, and no unresolved PHI locks the editor.</summary>
        private bool IsEditorActive => IsFullscreen && _isEditMode && _results.Count > 0 && !IsEditorLockedByPhi;

        /// <summary>True when at least one of the 32 FDI slots is currently Absent (available for adding a tooth).</summary>
        private bool HasAbsentTeeth => _results.Any(t => !t.IsPresent);

        /// <summary>True when any detected tooth finding includes a Grad-CAM spatial lesion heatmap.</summary>
        private bool HasAnyLesionHeatmap => _results.Any(t => t.Pathologies.Any(p => p.Heatmap is not null));

        /// <summary>True when the floating Hide/Show overlay button should appear on the radiograph stage.</summary>
        private bool CanToggleEditingOverlay =>
            IsEditorActive
            && !_isDrawingContour
            && SelectedTooth is { IsPresent: true, HasGeometry: true };

        /// <summary>True when Editor Mode has a valid target bounding box (actual or anatomically estimated) to zoom onto.</summary>
        private bool CanZoomSelectedTooth =>
            IsEditorActive
            && _imageWidth > 0
            && _imageHeight > 0
            && GetZoomTargetBox() is not null;

        /// <summary>True when the radiograph stage is currently zoomed onto the active/target tooth.</summary>
        private bool IsZoomedOnTooth => CanZoomSelectedTooth && _editorZoomEnabled;

        /// <summary>Computed zoom magnification factor (e.g., <c>2.8</c>) for the active zoom target, or <c>1.0</c>.</summary>
        private float CurrentZoomScale => GetZoomTargetBox() is { } box
            ? ToothAnatomyEstimator.ComputeBoxZoomScale(box, _imageWidth, _imageHeight, _isDrawingContour)
            : 1f;

        /// <summary>Inline CSS custom properties and zoom/pan transform string applied to <c>.radiograph-media</c>.</summary>
        private string RadiographMediaStyle => BuildRadiographMediaStyle();

        /// <summary>Count of teeth in <see cref="_results"/> whose clinical state differs from <see cref="_originalResults"/>.</summary>
        private int ModifiedCount => _results.Count(t => t.IsModified);

        /// <summary>True when at least one tooth has been modified relative to the baseline AI inference.</summary>
        private bool HasModifications => ModifiedCount > 0;

        /// <summary>Number of teeth currently marked Present in the active chart.</summary>
        private int PresentCount => _results.Count(t => t.IsPresent);

        /// <summary>Number of Present teeth with zero associated pathologies.</summary>
        private int SoundCount => _results.Count(t => t.IsPresent && t.IsSound);

        /// <summary>Number of Present teeth with one or more associated pathologies.</summary>
        private int PathologyCount => _results.Count(t => t.IsPresent && !t.IsSound);

        /// <summary>Number of teeth currently marked Absent in the active chart.</summary>
        private int AbsentCount => _results.Count(t => !t.IsPresent);

        /// <summary>Resolves the currently selected <see cref="ToothResult"/>, or <c>null</c> if none is selected.</summary>
        private ToothResult? SelectedTooth =>
            _selectedFdi is not null && _resultsByFdi.TryGetValue(_selectedFdi, out var tooth)
                ? tooth
                : null;

        /// <summary>Base SVG FDI label font size scaled proportionally to the radiograph's natural width.</summary>
        private float OverlayFontSize => MathF.Max(12f, MathF.Round(_imageWidth / 80f));

        /// <summary>Base SVG stroke width scaled proportionally to the radiograph's natural width.</summary>
        private float OverlayStrokeWidth => MathF.Max(1.5f, MathF.Round(_imageWidth / 450f));

        /// <summary>
        /// Present teeth with valid geometry matching the active filter, z-ordered so sound teeth paint first,
        /// diseased teeth paint above them, and the selected tooth paints last so its label is never obscured.
        /// </summary>
        private IEnumerable<ToothResult> OverlayTeeth => _results
            .Where(t => t.IsPresent && t.HasGeometry && MatchesFilter(t))
            .OrderBy(t => t.Fdi == _selectedFdi ? 2 : (t.IsSound ? 0 : 1));

        /// <summary>Subscribes to language updates, annotation store changes, and pending-study reopen requests.</summary>
        protected override void OnInitialized()
        {
            if (!_modelsLoaded)
            {
                _busyMessage = L["Progress_LoadingAiModels"];
            }
            L.LanguageChanged += OnLanguageChanged;
            AnnotationStore.StoreChanged += OnAnnotationStoreChanged;
            AnnotationStore.OpenStudyRequested += OnOpenStudyRequestedAsync;
        }

        /// <summary>
        /// Enforces the fullscreen-only Editor Mode constraint: exiting fullscreen immediately closes
        /// Editor Mode, resets per-tooth overlay hiding, and marks any active drawing session for cleanup.
        /// </summary>
        protected override void OnParametersSet()
        {
            if (!IsFullscreen && _isEditMode)
            {
                _isEditMode = false;
                _hideEditingOverlay = false;
                ClearDrawingFlags();
            }
        }

        /// <summary>Re-renders the workspace when the active UI language changes.</summary>
        private void OnLanguageChanged()
        {
            if (!_disposed) _ = InvokeAsync(StateHasChanged);
        }

        /// <summary>Reconciles the active radiograph if its saved edits were discarded from the global Pending dialog.</summary>
        private void OnAnnotationStoreChanged()
        {
            if (!_disposed) _ = InvokeAsync(SyncCurrentRadiographFromStoreAsync);
        }

        /// <summary>Marshals pending-study reopen requests from <c>MainLayout</c> onto the Blazor renderer thread.</summary>
        private Task OnOpenStudyRequestedAsync(string imageHash) =>
            _disposed ? Task.CompletedTask : InvokeAsync(() => OpenPendingStudyAsync(imageHash));

        /// <summary>
        /// Reloads a previously modified study from <see cref="IRadiographAnnotationStore"/> by its SHA-256 hash
        /// and paints it onto the workspace canvas along with its restored edits.
        /// </summary>
        private async Task OpenPendingStudyAsync(string imageHash)
        {
            if (_disposed || _busy || string.IsNullOrWhiteSpace(imageHash)) return;

            _browserOpen = false;
            _errorMessage = null;
            _busy = true;
            try
            {
                await UpdateProgressAsync(L["Progress_LoadingRadiograph"]);
                var picked = await AnnotationStore.LoadRadiographAsync(imageHash);
                if (_disposed) return;
                if (picked is null)
                {
                    _errorMessage = L["Pending_CouldNotReopenFile"];
                    return;
                }

                await OnBrowserImageSelectedAsync(picked);
            }
            catch (Exception ex)
            {
                _errorMessage = ex.Message;
                DentalLogMessages.WorkspaceOperationFailed(Logger, ex, ex.Message);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
                if (!_disposed) StateHasChanged();
            }
        }

        /// <summary>
        /// Checks whether the currently displayed radiograph's persisted record was deleted externally
        /// (e.g., via Discard in the Pending Modifications dialog) and reverts the on-screen chart if so.
        /// </summary>
        private async Task SyncCurrentRadiographFromStoreAsync()
        {
            if (_disposed || string.IsNullOrWhiteSpace(_currentImageHash) || !HasModifications || _originalResults.Count == 0)
            {
                return;
            }

            var stored = await AnnotationStore.GetAsync(_currentImageHash);
            if (!_disposed && stored is null)
            {
                // Keep clinician edits on screen when removal came from sending the study for review (not Discard).
                if (ReviewPrompt.ConsumeSubmitted(_currentImageHash))
                {
                    return;
                }

                ApplyResults(_originalResults.Select(t => t with { IsModified = false }).ToList());
                StateHasChanged();
            }
        }

        /// <summary>Looks up a tooth by FDI code for rendering its upper/lower arch circle.</summary>
        private ToothResult? GetToothOrDefault(string fdi) =>
            _resultsByFdi.TryGetValue(fdi, out var tooth) ? tooth : null;

        /// <summary>Evaluates whether a tooth satisfies the currently active status filter chip.</summary>
        private bool MatchesFilter(ToothResult tooth) => _filter switch
        {
            ToothFilter.Pathology => tooth.IsPresent && !tooth.IsSound,
            ToothFilter.Sound => tooth.IsPresent && tooth.IsSound,
            ToothFilter.Absent => !tooth.IsPresent,
            _ => true
        };

        /// <summary>Updates the active status filter chip.</summary>
        private void SetFilter(ToothFilter filter) => _filter = filter;

        /// <summary>
        /// Selects or deselects a tooth circle/overlay. While tracing a contour, clicking a tooth in the
        /// arch retargets drawing and smoothly pans/zooms to that tooth's logical position instead of cancelling.
        /// Always resets <see cref="_hideEditingOverlay"/> when the tooth changes.
        /// </summary>
        private void ToggleSelectTooth(string fdi)
        {
            _hideEditingOverlay = false;
            if (_isDrawingContour)
            {
                _drawingTargetFdi = fdi;
                _drawingZoomFdi = fdi;
                _selectedFdi = fdi;
                _editorZoomEnabled = true;
                return;
            }
            _selectedFdi = _selectedFdi == fdi ? null : fdi;
        }

        /// <summary>Clears the active tooth selection and resets temporary overlay hiding.</summary>
        private void ClearSelection()
        {
            _hideEditingOverlay = false;
            _selectedFdi = null;
        }

        /// <summary>Toggles temporary contour &amp; bounding-box hiding for unobstructed raw X-ray inspection.</summary>
        private void ToggleHideEditingOverlay() => _hideEditingOverlay = !_hideEditingOverlay;

        /// <summary>Maps a tooth's clinical status (or highest-priority pathology) to its CSS color tone class.</summary>
        private static string GetToothToneClass(ToothResult tooth)
        {
            if (!tooth.IsPresent) return "tone-absent";
            if (tooth.IsSound || tooth.Pathologies.Count == 0) return "tone-sound";
            return GetPathologyToneClass(tooth.Pathologies[0].Kind);
        }

        /// <summary>Maps a <see cref="PathologyKind"/> to its unified CSS color class shared across circles, badges, and legend.</summary>
        private static string GetPathologyToneClass(PathologyKind kind) => kind switch
        {
            PathologyKind.Caries => "tone-caries",
            PathologyKind.DeepCaries => "tone-deep-caries",
            PathologyKind.PeriapicalLesion => "tone-periapical",
            PathologyKind.Impacted => "tone-impacted",
            _ => "tone-deep-caries"
        };

        /// <summary>Formats a floating-point coordinate using invariant decimal points for SVG attributes and CSS transforms.</summary>
        private static string F(float value) =>
            value.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Serializes polygon vertices into the space-separated <c>"x,y"</c> syntax required by SVG <c>&lt;polygon&gt;</c>.</summary>
        private static string FormatPolygonPoints(List<Point2D> polygon) =>
            string.Join(" ", polygon.Select(p => $"{F(p.X)},{F(p.Y)}"));

        /// <summary>Returns the exact hex stroke/fill color for a tooth's SVG overlay (matching CSS circle tones).</summary>
        private static string GetToothColor(ToothResult tooth)
        {
            if (tooth.IsSound || tooth.Pathologies.Count == 0) return "#22C55E";
            return tooth.Pathologies[0].Kind switch
            {
                PathologyKind.Caries => "#F59E0B",
                PathologyKind.DeepCaries => "#EF4444",
                PathologyKind.PeriapicalLesion => "#EC4899",
                PathologyKind.Impacted => "#A855F7",
                _ => "#EF4444"
            };
        }

        /// <summary>Returns a high-contrast foreground text color for the FDI SVG badge background.</summary>
        private static string GetToothTextColor(ToothResult tooth)
        {
            if (tooth.IsSound || tooth.Pathologies.Count == 0) return "#052E16";
            return tooth.Pathologies[0].Kind == PathologyKind.Caries ? "#451A03" : "#FFFFFF";
        }

        /// <summary>Returns the concise label rendered inside each tooth's SVG badge (FDI number only).</summary>
        private static string GetToothLabel(ToothResult tooth) => tooth.Fdi;

        /// <summary>Estimates the SVG pill width needed for a tooth's FDI badge (adding room for the modified dot).</summary>
        private static float EstimateBadgeWidth(string label, bool isModified, float fontSize) =>
            label.Length * fontSize * 0.60f
            + fontSize * 0.75f
            + (isModified ? fontSize * 0.55f : 0f);

        /// <summary>
        /// Renders an SVG <c>&lt;text&gt;</c> element via <see cref="RenderTreeBuilder"/> because the
        /// Razor compiler reserves the literal <c>&lt;text&gt;</c> tag as a C# block directive (RZ1023).
        /// </summary>
        private static RenderFragment RenderSvgText(
            float x, float y, string fill, float fontSize, string content) => builder =>
        {
            builder.OpenElement(0, "text");
            builder.AddAttribute(1, "x", F(x));
            builder.AddAttribute(2, "y", F(y));
            builder.AddAttribute(3, "fill", fill);
            builder.AddAttribute(4, "font-size", F(fontSize));
            builder.AddAttribute(5, "font-weight", "700");
            builder.AddAttribute(6, "font-family", "Roboto, system-ui, sans-serif");
            builder.AddContent(7, content);
            builder.CloseElement();
        };

        /// <summary>Updates the busy pill text and yields briefly so the browser paints before heavy WASM/WebGPU work.</summary>
        private async Task UpdateProgressAsync(string message)
        {
            _busyMessage = message;
            if (!_disposed) StateHasChanged();
            await Task.Delay(30);
        }

        /// <summary>
        /// On first render, initializes localization and preloads both ONNX models.
        /// On every render, synchronizes the JS contour-drawing session with <see cref="_isDrawingContour"/>.
        /// </summary>
        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                await L.InitializeAsync();

                if (InferenceService.IsLoaded)
                {
                    _busyMessage = null;
                    _modelInfo = await InferenceService.GetModelInfoAsync();
                    if (!_disposed) StateHasChanged();
                }
                else
                {
                    _busy = true;
                    try
                    {
                        await InferenceService.EnsureModelsLoadedAsync(UpdateProgressAsync);
                        _modelInfo = await InferenceService.GetModelInfoAsync();
                    }
                    catch (Exception ex)
                    {
                        _errorMessage = ex.Message;
                        DentalLogMessages.WorkspaceOperationFailed(Logger, ex, ex.Message);
                    }
                    finally
                    {
                        _busy = false;
                        _busyMessage = null;
                        if (!_disposed) StateHasChanged();
                    }
                }
            }

            // Synchronize the JS pointer-drawing session deterministically on the render lifecycle.
            if (!_disposed && _isDrawingContour && _drawSession is null && !_drawSessionAttaching && _imageWidth > 0 && _imageHeight > 0)
            {
                await AttachDrawSessionAsync();
            }
            else if (!_isDrawingContour && _drawSession is not null)
            {
                await DisposeDrawSessionAsync();
            }
        }

        /// <summary>Opens the custom in-app Material 3 radiograph folder browser dialog.</summary>
        private void OpenBrowserDialog() => _browserOpen = true;

        /// <summary>Opens the AI Model Information modal dialog, loading model metadata on demand if needed.</summary>
        private async Task OpenModelInfoDialogAsync()
        {
            _modelInfo ??= await InferenceService.GetModelInfoAsync();
            if (!_disposed)
            {
                _modelInfoOpen = true;
            }
        }

        /// <summary>Closes the AI Model Information modal dialog.</summary>
        private void CloseModelInfoDialog() => _modelInfoOpen = false;

        /// <summary>
        /// Loads a radiograph selected from the folder browser, native WinUI picker, or pending list:
        /// resets prior chart state, computes its SHA-256 hash, paints it onto the canvas, and restores saved edits.
        /// </summary>
        private async Task OnBrowserImageSelectedAsync(PickedRadiograph picked)
        {
            await ResetChartStateAsync();
            _errorMessage = null;
            _currentImageHash = ComputeSha256Hex(picked.Bytes);
            _currentFileName = picked.FileName;
            _currentSourcePath = picked.SourcePath;
            _busy = true;
            try
            {
                await UpdateProgressAsync(L.Format("Progress_LoadingFile", picked.FileName));
                var dims = await InferenceService.LoadRadiographBytesToCanvasAsync(
                    picked.Bytes, picked.ContentType, _canvas);
                ApplyLoadedDimensions(dims);
                if (_imageLoaded)
                {
                    await RestoreSavedAnnotationsAsync(_currentImageHash);
                    await ScanLoadedRadiographForPhiAsync(picked.Bytes, openIfDetected: true);
                }
            }
            catch (Exception ex)
            {
                ApplyLoadedDimensions(null);
                _currentImageHash = null;
                _currentFileName = null;
                _currentSourcePath = null;
                _errorMessage = ex.Message;
                DentalLogMessages.WorkspaceOperationFailed(Logger, ex, ex.Message);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
            }
        }

        /// <summary>Invokes the host's native single-file picker (WinUI <c>FileOpenPicker</c>) as a fallback.</summary>
        private async Task PickNativeRadiographAsync()
        {
            _errorMessage = null;
            try
            {
                var picked = await PickerService.PickRadiographAsync();
                if (picked is null) return;
                await OnBrowserImageSelectedAsync(picked);
            }
            catch (Exception ex)
            {
                _errorMessage = ex.Message;
                DentalLogMessages.WorkspaceOperationFailed(Logger, ex, ex.Message);
            }
        }

        /// <summary>Handles selection from the hidden HTML <c>&lt;input type="file"&gt;</c> fallback on WebAssembly.</summary>
        private async Task OnFileSelected()
        {
            _browserOpen = false;
            await ResetChartStateAsync();
            _errorMessage = null;
            _currentImageHash = null;
            _currentFileName = null;
            _currentSourcePath = null;
            _busy = true;
            try
            {
                await UpdateProgressAsync(L["Progress_LoadingRadiograph"]);
                var dims = await InferenceService.LoadRadiographToCanvasAsync(_fileInput, _canvas);
                ApplyLoadedDimensions(dims);
                if (_imageLoaded && dims is not null)
                {
                    _currentImageHash = dims.ContentHash;
                    _currentFileName = dims.FileName;
                    await RestoreSavedAnnotationsAsync(_currentImageHash);

                    byte[]? headerBytes = null;
                    try
                    {
                        var b64 = await JS.InvokeAsync<string?>("phiDeidInterop.readSelectedFileHeaderBase64", _fileInput);
                        if (!string.IsNullOrWhiteSpace(b64))
                        {
                            headerBytes = Convert.FromBase64String(b64);
                        }
                    }
                    catch (Exception ex) when (ex is JSException or FormatException or InvalidOperationException)
                    {
                        DentalExceptionTelemetry.RecordWarning(nameof(Home), "read_header_bytes", ex);
                        headerBytes = null;
                    }

                    await ScanLoadedRadiographForPhiAsync(headerBytes, openIfDetected: true);
                }
            }
            catch (Exception ex)
            {
                ApplyLoadedDimensions(null);
                _errorMessage = ex.Message;
                DentalLogMessages.WorkspaceOperationFailed(Logger, ex, ex.Message);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
            }
        }

        private HardwareDiagnosticsSnapshot? _cachedHardwareDiagnostics;

        /// <summary>Loads zero-PHI hardware &amp; GPU diagnostics once per session via JS interop.</summary>
        private async Task<HardwareDiagnosticsSnapshot?> GetHardwareDiagnosticsAsync()
        {
            if (_cachedHardwareDiagnostics is not null)
            {
                return _cachedHardwareDiagnostics;
            }

            try
            {
                _cachedHardwareDiagnostics = await JS.InvokeAsync<HardwareDiagnosticsSnapshot?>("appInterop.getHardwareDiagnostics");
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                DentalExceptionTelemetry.RecordWarning(nameof(Home), "get_hardware_diagnostics", ex);
                _cachedHardwareDiagnostics = null;
            }

            return _cachedHardwareDiagnostics;
        }

        /// <summary>Clears chart results, selection, filter, and editor/drawing state before loading a new X-ray.</summary>
        private async Task ResetChartStateAsync()
        {
            _isEditMode = false;
            _hideEditingOverlay = false;
            ClearDrawingFlags();
            await DisposeDrawSessionAsync();
            _originalResults = [];
            _originalResultsByFdi = [];
            _results = [];
            _resultsByFdi = [];
            _filter = ToothFilter.All;
            _selectedFdi = null;
            _ephemeralPatient = null;
            _isDeidentified = false;
            _phiWarningDismissed = false;
            _phiDialogOpen = false;
            _phiPreviewDataUrl = null;
            _phiDetectedRegions = [];
            _phiMetadataEntries = [];
        }

        /// <summary>Clears in-progress contour drawing flags without awaiting JS disposal.</summary>
        private void ClearDrawingFlags()
        {
            _isDrawingContour = false;
            _drawingTargetFdi = null;
            _drawingZoomFdi = null;
            _draftPointCount = 0;
        }

        /// <summary>Updates image dimension fields and <see cref="_imageLoaded"/> from canvas loader output.</summary>
        private void ApplyLoadedDimensions(ImageDimensions? dims)
        {
            if (dims is not null)
            {
                _imageWidth = dims.Width;
                _imageHeight = dims.Height;
                _imageLoaded = true;
            }
            else
            {
                _imageLoaded = false;
                _imageWidth = 0;
                _imageHeight = 0;
            }
        }

        /// <summary>
        /// Executes fresh dual-model ONNX inference on the loaded radiograph, sets both baseline and active
        /// charts to the new inference output, and removes any superseded saved edits for this image hash.
        /// </summary>
        private async Task RunAnalysisAsync()
        {
            if (!_modelsLoaded || !_imageLoaded) return;

            _busy = true;
            _isEditMode = false;
            _hideEditingOverlay = false;
            ClearDrawingFlags();
            await DisposeDrawSessionAsync();
            _selectedFdi = null;
            _errorMessage = null;
            try
            {
                var sw = Stopwatch.StartNew();
                var fresh = await InferenceService.AnalyzeRadiographAsync(_canvas, UpdateProgressAsync);
                sw.Stop();
                _originalResults = fresh;
                _originalResultsByFdi = fresh.ToDictionary(t => t.Fdi);
                ApplyResults(fresh);

                var hardware = await GetHardwareDiagnosticsAsync();
                var modelInfo = await InferenceService.GetModelInfoAsync();
                var pipelineMode = modelInfo.DiseaseCropReport is not null ? "two_stage_crop" : "dual_seg";
                var appVariant = OperatingSystem.IsBrowser() ? "wasm" : "winui";
                var telemetryProps = InferenceTelemetryBuilder.BuildProperties(
                    appVariant: appVariant,
                    aiModelVersion: AppReleaseManifest.CurrentVersion.AiVersion,
                    pipelineMode: pipelineMode,
                    teethPresent: fresh.Count(t => t.IsPresent),
                    imageWidth: _imageWidth,
                    imageHeight: _imageHeight,
                    hardware: hardware,
                    appVersion: AppReleaseManifest.CurrentVersion.FullVersion);

                RemoteTelemetry.RecordUsageEvent(
                    "inference_completed",
                    durationMs: sw.ElapsedMilliseconds,
                    properties: telemetryProps);
                // Flush immediately after a completed inference so single-radiograph sessions aren't lost waiting for batch fill.
                _ = RemoteTelemetry.FlushAsync();

                if (!string.IsNullOrWhiteSpace(_currentImageHash))
                {
                    // Persist the unedited baseline inference so even unedited studies appear in Pending Reviews
                    // and can be submitted to expand the training dataset.
                    await AnnotationStore.SaveAsync(new RadiographRecord(
                        ImageHash: _currentImageHash,
                        FileName: _currentFileName,
                        ImageWidth: _imageWidth,
                        ImageHeight: _imageHeight,
                        UpdatedAt: DateTimeOffset.UtcNow,
                        OriginalResults: fresh,
                        Results: fresh,
                        SourcePath: _currentSourcePath));
                }

                // Show the non-dismissible 5s Buy Me a Coffee support toast (both WebUI & WinUI)
                // and the 10s offline desktop download toast (WebAssembly only) after each inference.
                SupportToast.Show();
                OfflineAppToast.Show();
            }
            catch (Exception ex)
            {
                _errorMessage = ex.Message;
                DentalLogMessages.WorkspaceOperationFailed(Logger, ex, ex.Message);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
            }
        }

        /// <summary>
        /// Opens the opt-in review submission consent dialog for the active post-inference study.
        /// Only attaches PNG bytes that were explicitly verified clean (0 PHI marks) or redacted/cropped via the PHI dialog.
        /// </summary>
        private async Task OpenReviewConsentFromWorkspaceAsync()
        {
            CloseShareMenu();
            if (_results.Count == 0 || string.IsNullOrWhiteSpace(_currentImageHash))
            {
                return;
            }

            // CRITICAL PRIVACY GUARANTEE: only attach verified-clean / redacted PNG bytes cached by the PHI flow.
            byte[]? anonymizedPng = ReviewPrompt.GetDeidentifiedPng(_currentImageHash);

            var record = new RadiographRecord(
                ImageHash: _currentImageHash,
                FileName: _currentFileName,
                ImageWidth: _imageWidth,
                ImageHeight: _imageHeight,
                UpdatedAt: DateTimeOffset.UtcNow,
                OriginalResults: _originalResults,
                Results: _results);

            ReviewPrompt.RequestOpen(new ReviewSubmissionRequest(
                OriginalHash: _currentImageHash,
                Record: record,
                AnonymizedPngBytes: anonymizedPng,
                HasUnresolvedPhi: HasUnresolvedPhi));
            await Task.CompletedTask;
        }

        /// <summary>Toggles fullscreen Editor Mode on or off, aborting any active contour draft on exit.</summary>
        private async Task ToggleEditModeAsync()
        {
            if (!IsFullscreen || _results.Count == 0 || IsEditorLockedByPhi) return;
            _isEditMode = !_isEditMode;
            _hideEditingOverlay = false;
            if (_isEditMode)
            {
                _editorZoomEnabled = true;
            }
            else if (_isDrawingContour)
            {
                await CancelContourDrawingAsync();
            }
        }

        /// <summary>Enters contour-drawing mode from the toolbar "Add tooth" button, zooming to the most logical missing slot.</summary>
        private void StartAddToothDrawing()
        {
            if (!IsEditorActive || !HasAbsentTeeth) return;
            _hideEditingOverlay = false;
            if (SelectedTooth is { IsPresent: false } selectedAbsent)
            {
                _drawingTargetFdi = selectedAbsent.Fdi;
                _drawingZoomFdi = selectedAbsent.Fdi;
            }
            else
            {
                _selectedFdi = null;
                _drawingTargetFdi = null;
                _drawingZoomFdi = ToothAnatomyEstimator.PickMostLogicalMissingFdi(_results, _resultsByFdi, SelectedTooth);
            }
            _draftPointCount = 0;
            _editorZoomEnabled = true;
            _isDrawingContour = true;
        }

        /// <summary>Enters contour-drawing mode for a specific FDI slot (drawing an absent tooth or redrawing an existing one).</summary>
        private void StartDrawContourForTooth(string fdi)
        {
            if (!IsEditorActive) return;
            _hideEditingOverlay = false;
            _drawingTargetFdi = fdi;
            _drawingZoomFdi = fdi;
            _draftPointCount = 0;
            _editorZoomEnabled = true;
            _isDrawingContour = true;
        }

        /// <summary>Starts the JavaScript <c>contourDrawInterop</c> pointer session on <see cref="_drawSvg"/>.</summary>
        private async Task AttachDrawSessionAsync()
        {
            _drawSessionAttaching = true;
            try
            {
                _dotNetRef ??= DotNetObjectReference.Create(this);
                var session = await JS.InvokeAsync<IJSObjectReference?>(
                    "contourDrawInterop.startSession",
                    _drawSvg,
                    _imageWidth,
                    _imageHeight,
                    _dotNetRef);

                if (_disposed || !_isDrawingContour)
                {
                    if (session is not null)
                    {
                        await session.InvokeVoidAsync("dispose");
                        await session.DisposeAsync();
                    }
                    return;
                }

                _drawSession = session;
            }
            catch (JSException ex)
            {
                DentalExceptionTelemetry.RecordWarning(nameof(Home), "contour_draw_start", ex);
                ClearDrawingFlags();
            }
            finally
            {
                _drawSessionAttaching = false;
            }
        }

        /// <summary>Detaches DOM listeners and disposes the active JS contour-drawing handle.</summary>
        private async Task DisposeDrawSessionAsync()
        {
            if (_drawSession is not null)
            {
                var session = _drawSession;
                _drawSession = null;
                try
                {
                    await session.InvokeVoidAsync("dispose");
                    await session.DisposeAsync();
                }
                catch (JSException ex)
                {
                    DentalExceptionTelemetry.RecordWarning(nameof(Home), "contour_draw_cleanup", ex);
                    // Ignore cleanup errors during navigation or WebView shutdown.
                }
            }
        }

        /// <summary>Removes the last clicked vertex from the active contour draft via JS interop.</summary>
        private async Task UndoDraftPointAsync()
        {
            if (_drawSession is null) return;
            try { await _drawSession.InvokeVoidAsync("undoPoint"); }
            catch (JSException) { /* Ignore interop errors */ }
        }

        /// <summary>Closes and commits the current point-by-point contour draft via JS interop.</summary>
        private async Task FinishDraftContourAsync()
        {
            if (_drawSession is null) return;
            try { await _drawSession.InvokeAsync<bool>("finish"); }
            catch (JSException) { /* Ignore interop errors */ }
        }

        /// <summary>Cancels contour drawing, clears target state, and disposes the JS drawing session.</summary>
        private async Task CancelContourDrawingAsync()
        {
            ClearDrawingFlags();
            await DisposeDrawSessionAsync();
        }

        /// <summary>JS callback updating <see cref="_draftPointCount"/> whenever a vertex is added or undone.</summary>
        [JSInvokable]
        public void OnDraftPointCountChanged(int count)
        {
            if (!_disposed && _draftPointCount != count)
            {
                _draftPointCount = count;
                StateHasChanged();
            }
        }

        /// <summary>JS callback invoked when the user presses Escape during contour drawing.</summary>
        [JSInvokable]
        public async Task OnContourCancelled()
        {
            if (_disposed) return;
            await CancelContourDrawingAsync();
            await InvokeAsync(StateHasChanged);
        }

        /// <summary>
        /// JS callback invoked when the user finishes tracing a tooth contour.
        /// Resolves the target FDI (explicit or centroid-inferred), delegates polygon clamping and
        /// bounding-box derivation to <see cref="DentalChartEditor.ApplyManualContour"/>, selects and
        /// zooms onto the tooth, and persists immediately.
        /// </summary>
        [JSInvokable]
        public async Task OnContourCompleted(List<Point2D> rawPoints)
        {
            if (_disposed) return;
            var targetFdi = _drawingTargetFdi;
            await CancelContourDrawingAsync();

            if (!IsEditorActive || rawPoints is null || rawPoints.Count < 3 || _imageWidth <= 0 || _imageHeight <= 0)
            {
                await InvokeAsync(StateHasChanged);
                return;
            }

            float cx = (rawPoints.Min(p => p.X) + rawPoints.Max(p => p.X)) * 0.5f;
            float cy = (rawPoints.Min(p => p.Y) + rawPoints.Max(p => p.Y)) * 0.5f;

            var resolvedFdi = !string.IsNullOrWhiteSpace(targetFdi) && _resultsByFdi.ContainsKey(targetFdi)
                ? targetFdi
                : ToothAnatomyEstimator.SuggestBestAbsentFdi(_results, cx, cy, _imageWidth, _imageHeight);

            if (string.IsNullOrWhiteSpace(resolvedFdi))
            {
                await InvokeAsync(StateHasChanged);
                return;
            }

            var updatedList = DentalChartEditor.ApplyManualContour(
                _results, _originalResultsByFdi, resolvedFdi, rawPoints, _imageWidth, _imageHeight);

            if (updatedList is not null)
            {
                _selectedFdi = resolvedFdi;
                _hideEditingOverlay = false;
                _editorZoomEnabled = true;
                ApplyResults(updatedList);
                await PersistAnnotationsAsync();
            }

            if (!_disposed) await InvokeAsync(StateHasChanged);
        }

        /// <summary>Toggles between zoomed tooth focus and full panoramic view inside Editor Mode.</summary>
        private void ToggleEditorZoom() => _editorZoomEnabled = !_editorZoomEnabled;

        /// <summary>Resolves the bounding box to zoom onto (actual geometry or anatomically estimated missing tooth).</summary>
        private (float X1, float Y1, float X2, float Y2)? GetZoomTargetBox()
        {
            if (_imageWidth <= 0 || _imageHeight <= 0) return null;

            if (_isDrawingContour)
            {
                var focusFdi = _drawingTargetFdi
                    ?? _drawingZoomFdi
                    ?? ToothAnatomyEstimator.PickMostLogicalMissingFdi(_results, _resultsByFdi, SelectedTooth);
                if (string.IsNullOrWhiteSpace(focusFdi)) return null;

                if (_resultsByFdi.TryGetValue(focusFdi, out var existing) && existing.IsPresent && existing.HasGeometry)
                {
                    return (existing.X1, existing.Y1, existing.X2, existing.Y2);
                }

                return ToothAnatomyEstimator.EstimateAnatomicalToothBox(
                    _results, _resultsByFdi, focusFdi, _imageWidth, _imageHeight);
            }

            if (SelectedTooth is { IsPresent: true, HasGeometry: true } tooth)
            {
                return (tooth.X1, tooth.Y1, tooth.X2, tooth.Y2);
            }

            return null;
        }

        /// <summary>Builds the inline CSS variables and edge-clamped zoom/pan transform for <c>.radiograph-media</c>.</summary>
        private string BuildRadiographMediaStyle()
        {
            if (_imageWidth <= 0 || _imageHeight <= 0) return string.Empty;

            var baseVars = $"--img-w: {_imageWidth}; --img-h: {_imageHeight};";
            if (!IsZoomedOnTooth || GetZoomTargetBox() is not { } box)
            {
                return baseVars;
            }

            var (scale, tx, ty) = ToothAnatomyEstimator.ComputeZoomPan(
                box, _imageWidth, _imageHeight, _isDrawingContour);
            return $"{baseVars} transform: scale({F(scale)}) translate({F(tx)}%, {F(ty)}%);";
        }

        /// <summary>Toggles the selected tooth between Present and Absent in Editor Mode and persists.</summary>
        private async Task ToggleSelectedPresentAsync(bool makePresent)
        {
            if (!IsEditorActive || SelectedTooth is not { } current || current.IsPresent == makePresent) return;
            ApplyResults(DentalChartEditor.TogglePresent(_results, _originalResultsByFdi, current.Fdi, makePresent));
            await PersistAnnotationsAsync();
        }

        /// <summary>Toggles a single pathology on the selected Present tooth in Editor Mode and persists.</summary>
        private async Task ToggleSelectedPathologyAsync(PathologyKind kind)
        {
            if (!IsEditorActive || SelectedTooth is not { IsPresent: true } current) return;
            ApplyResults(DentalChartEditor.TogglePathology(_results, _originalResultsByFdi, current.Fdi, kind));
            await PersistAnnotationsAsync();
        }

        /// <summary>Reassigns (or swaps) the selected Present tooth to a new FDI slot and persists.</summary>
        private async Task OnReassignFdiChangedAsync(ChangeEventArgs e)
        {
            if (!IsEditorActive || SelectedTooth is not { IsPresent: true } source) return;

            var targetFdi = e.Value?.ToString();
            if (string.IsNullOrWhiteSpace(targetFdi)
                || string.Equals(targetFdi, source.Fdi, StringComparison.Ordinal)
                || !_resultsByFdi.ContainsKey(targetFdi))
            {
                return;
            }

            ApplyResults(DentalChartEditor.ReassignFdi(_results, _originalResultsByFdi, source.Fdi, targetFdi));
            _selectedFdi = targetFdi;
            _hideEditingOverlay = false;
            await PersistAnnotationsAsync();
        }

        /// <summary>Reverts only the currently selected tooth slot back to its baseline AI inference state.</summary>
        private async Task ResetSelectedToothAsync()
        {
            if (!IsEditorActive || SelectedTooth is not { IsModified: true } current) return;
            ApplyResults(DentalChartEditor.ResetTooth(_results, _originalResultsByFdi, current.Fdi));
            await PersistAnnotationsAsync();
        }

        /// <summary>Reverts all 32 teeth back to the baseline AI inference and deletes the stored study record.</summary>
        private async Task ResetAllEditsAsync()
        {
            if (_originalResults.Count == 0) return;

            ApplyResults(_originalResults.Select(t => t with { IsModified = false }).ToList());

            if (!string.IsNullOrWhiteSpace(_currentImageHash))
            {
                await AnnotationStore.DeleteAsync(_currentImageHash);
            }
        }

        /// <summary>Replaces <see cref="_results"/> and rebuilds the O(1) <see cref="_resultsByFdi"/> lookup index.</summary>
        private void ApplyResults(IReadOnlyList<ToothResult> results)
        {
            _results = results;
            _resultsByFdi = results.ToDictionary(t => t.Fdi);
        }

        /// <summary>Restores saved baseline and edited chart results when reopening a modified radiograph.</summary>
        private async Task RestoreSavedAnnotationsAsync(string? imageHash)
        {
            if (string.IsNullOrWhiteSpace(imageHash)) return;

            var saved = await AnnotationStore.GetAsync(imageHash);
            if (saved is null || saved.Results.Count == 0) return;

            _originalResults = saved.OriginalResults.Count > 0 ? saved.OriginalResults : saved.Results;
            _originalResultsByFdi = _originalResults.ToDictionary(t => t.Fdi);
            ApplyResults(DentalChartEditor.RecomputeModifiedFlags(saved.Results, _originalResultsByFdi));

            // Backfill SourcePath for records saved prior to direct pending-study reopen support.
            if (string.IsNullOrWhiteSpace(saved.SourcePath) && !string.IsNullOrWhiteSpace(_currentSourcePath))
            {
                await AnnotationStore.SaveAsync(saved with { SourcePath = _currentSourcePath });
            }
        }

        /// <summary>Persists the full <see cref="RadiographRecord"/> when modified, or removes it when reverted to baseline.</summary>
        private async Task PersistAnnotationsAsync()
        {
            if (string.IsNullOrWhiteSpace(_currentImageHash)) return;

            if (HasModifications)
            {
                var record = new RadiographRecord(
                    ImageHash: _currentImageHash,
                    FileName: _currentFileName,
                    ImageWidth: _imageWidth,
                    ImageHeight: _imageHeight,
                    UpdatedAt: DateTimeOffset.UtcNow,
                    OriginalResults: _originalResults,
                    Results: _results,
                    SourcePath: _currentSourcePath);
                await AnnotationStore.SaveAsync(record);
            }
            else
            {
                await AnnotationStore.DeleteAsync(_currentImageHash);
            }
        }

        /// <summary>Computes a lowercase 64-character SHA-256 hex digest matching JS <c>crypto.subtle.digest</c>.</summary>
        private static string ComputeSha256Hex(byte[] bytes) =>
            Convert.ToHexStringLower(SHA256.HashData(bytes));

        /// <summary>Toggles the unified Share rolldown menu and computes its viewport-clamped screen coordinates.</summary>
        private async Task ToggleShareMenuAsync()
        {
            if ((_results.Count == 0 && !_imageLoaded) || _busy)
            {
                _shareMenuOpen = false;
                return;
            }

            if (_shareMenuOpen)
            {
                _shareMenuOpen = false;
                return;
            }

            try
            {
                _shareMenuPosition = await JS.InvokeAsync<DropdownPosition?>(
                    "appInterop.measureDropdownPosition",
                    _shareTriggerBtn,
                    330);
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                DentalExceptionTelemetry.RecordWarning(nameof(Home), "share_menu_position", ex);
                _shareMenuPosition = null;
            }

            if (!_disposed)
            {
                _shareMenuOpen = true;
            }
        }

        /// <summary>Closes the unified Share rolldown menu.</summary>
        private void CloseShareMenu() => _shareMenuOpen = false;

        /// <summary>Dismisses the unified Share rolldown menu when Escape is pressed.</summary>
        /// <param name="e">Keyboard event arguments.</param>
        private void OnShareMenuKeyDown(KeyboardEventArgs e)
        {
            if (string.Equals(e.Key, "Escape", StringComparison.Ordinal))
            {
                _shareMenuOpen = false;
            }
        }

        /// <summary>
        /// Captures the current 32-tooth chart (including any clinician edits) and opens the
        /// adaptive HL7 FHIR R4/R5 Export &amp; Share dialog.
        /// </summary>
        private void OpenFhirShareDialog()
        {
            _shareMenuOpen = false;
            if (_results.Count == 0)
            {
                return;
            }

            _fhirExportInput = new FhirExportInput(
                Teeth: _results,
                AppVersion: AppReleaseManifest.CurrentVersion,
                RadiographFileName: _currentFileName,
                ImageHash: _currentImageHash,
                ImageWidth: _imageWidth,
                ImageHeight: _imageHeight);
            _fhirShareOpen = true;
        }

        /// <summary>Closes the HL7 FHIR R4/R5 Export &amp; Share dialog.</summary>
        private void CloseFhirShareDialog() => _fhirShareOpen = false;

        /// <summary>
        /// Captures a compact JPEG snapshot of the live radiograph canvas along with the current
        /// 32-tooth chart and opens the Printable / PDF Clinical Summary Sheet dialog.
        /// </summary>
        private async Task OpenClinicalSummaryDialogAsync()
        {
            _shareMenuOpen = false;
            if (_results.Count == 0 || _disposed)
            {
                return;
            }

            string? snapshotUrl = null;
            if (_imageLoaded)
            {
                try
                {
                    snapshotUrl = await JS.InvokeAsync<string?>(
                        "appInterop.captureCanvasDataUrl",
                        _canvas,
                        1400,
                        0.88);
                }
                catch (Exception ex) when (ex is JSException or InvalidOperationException)
                {
                    DentalExceptionTelemetry.RecordWarning(nameof(Home), "snapshot_capture", ex);
                    snapshotUrl = null;
                }
            }

            if (_disposed)
            {
                return;
            }

            _clinicalSummaryInput = new ClinicalSummaryInput(
                Teeth: _results,
                AppVersion: AppReleaseManifest.CurrentVersion,
                RadiographFileName: _currentFileName,
                ImageHash: _currentImageHash,
                ImageWidth: _imageWidth,
                ImageHeight: _imageHeight,
                RadiographDataUrl: snapshotUrl);
            _clinicalSummaryOpen = true;
        }

        /// <summary>Closes the Printable / PDF Clinical Summary Sheet dialog.</summary>
        private void CloseClinicalSummaryDialog() => _clinicalSummaryOpen = false;

        /// <summary>
        /// Runs 100% offline PHI detection on the loaded radiograph: inspects PNG/JPEG embedded text
        /// metadata in pure C# and scans outer perimeter strips via vendored Tesseract.js (EN+FR).
        /// Opens <c>PhiDeidentificationDialog</c> automatically whenever burned-in text or metadata is found.
        /// </summary>
        /// <param name="rawHeaderBytes">Optional raw bytes (full file or 128 KB header) for metadata inspection.</param>
        /// <param name="openIfDetected">When <c>true</c>, opens the review modal automatically if any PHI/text is found.</param>
        private async Task ScanLoadedRadiographForPhiAsync(byte[]? rawHeaderBytes, bool openIfDetected)
        {
            if (_disposed || !_imageLoaded)
            {
                return;
            }

            _phiWarningDismissed = false;

            // Step 1: Parse embedded PNG/JPEG text metadata in pure C#.
            var metadataLines = rawHeaderBytes is { Length: > 0 }
                ? RadiographPhiDetector.ExtractEmbeddedTextMetadata(rawHeaderBytes)
                : [];
            _phiMetadataEntries = metadataLines;

            // Step 2: Run offline perimeter OCR via vendored Tesseract.js (non-fatal if unavailable).
            await UpdateProgressAsync(L["Progress_ScanningPatientInfo"]);
            var regions = new List<PhiRegionBox>();
            try
            {
                var ocrOutcome = await JS.InvokeAsync<JsPhiScanOutcome?>("phiDeidInterop.scanPerimeterText", _canvas);
                if (ocrOutcome is { Available: false } && !string.IsNullOrWhiteSpace(ocrOutcome.Error))
                {
                    DentalLogMessages.OfflinePhiOcrUnavailable(Logger, ocrOutcome.Error);
                }

                if (ocrOutcome?.Lines is { Count: > 0 })
                {
                    var idx = 0;
                    foreach (var line in ocrOutcome.Lines)
                    {
                        var bw = Math.Abs(line.X2 - line.X1);
                        var bh = Math.Abs(line.Y2 - line.Y1);
                        if (!RadiographPhiDetector.IsPlausibleBurnedInText(
                            line.Text, line.Confidence, bw, bh, _imageWidth, _imageHeight))
                        {
                            continue;
                        }

                        idx++;
                        var kind = RadiographPhiDetector.ClassifyOcrLine(line.Text);
                        var isHorizontal = bw >= bh;
                        regions.Add(new PhiRegionBox(
                            Id: $"ocr-{idx}",
                            X1: line.X1,
                            Y1: line.Y1,
                            X2: line.X2,
                            Y2: line.Y2,
                            Text: line.Text,
                            Confidence: line.Confidence,
                            Kind: kind,
                            IsSelected: isHorizontal || kind == PhiRegionKind.PatientInfo,
                            IsManual: false));
                    }
                }
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                DentalExceptionTelemetry.RecordWarning(nameof(Home), "offline_phi_ocr", ex);
                // Graceful fallback: metadata check & manual redaction remain available even if OCR fails.
            }

            if (_disposed)
            {
                return;
            }

            var finalRegions = RadiographPhiDetector.PropagatePatientInfoToHeaderBlock(regions);
            _phiDetectedRegions = finalRegions;
            if (HasUnresolvedPhi)
            {
                _isEditMode = false;
            }

            // Step 3: Temporarily parse family name, first name, DOB, and ID (held in RAM only).
            var parsed = RadiographPhiDetector.ParsePatientInfo(
                finalRegions.Select(r => r.Text),
                metadataLines);
            _ephemeralPatient = parsed.HasAnyField ? parsed : null;

            // Step 4: Automatically present the Review & Redact modal when text overlays or metadata exist.
            if (openIfDetected && (regions.Count > 0 || metadataLines.Count > 0))
            {
                await PrepareAndOpenPhiDialogAsync();
            }
            else if (regions.Count == 0 && metadataLines.Count == 0 && !string.IsNullOrWhiteSpace(_currentImageHash))
            {
                // OCR and metadata checks confirmed zero PHI: cache the clean metadata-stripped canvas PNG.
                await CacheDeidentifiedCanvasPngAsync(_currentImageHash);
            }
        }

        /// <summary>
        /// Exports the active de-identified canvas as a metadata-free PNG and caches it in
        /// <see cref="IReviewSubmissionPromptService"/> under the provided hash key(s).
        /// </summary>
        private async Task CacheDeidentifiedCanvasPngAsync(params string?[] hashKeys)
        {
            try
            {
                var base64 = await JS.InvokeAsync<string?>("phiDeidInterop.exportCleanPng", _canvas, "anonymized.png", false);
                if (string.IsNullOrWhiteSpace(base64)) return;

                var bytes = Convert.FromBase64String(base64);
                foreach (var key in hashKeys)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        ReviewPrompt.SetDeidentifiedPng(key, bytes);
                    }
                }
            }
            catch (JSException ex)
            {
                DentalExceptionTelemetry.RecordWarning(nameof(Home), "capture_clean_png", ex);
                // If PNG capture fails, review submissions will only succeed for already-known radiographs.
            }
        }

        /// <summary>Opens the Radiograph De-identification &amp; Patient Info Review modal manually from the toolbar.</summary>
        private async Task OpenPhiDeidentificationDialogAsync()
        {
            if (!_imageLoaded || _busy || _disposed)
            {
                return;
            }

            await PrepareAndOpenPhiDialogAsync();
        }

        /// <summary>Captures a preview snapshot of the active radiograph canvas and displays <c>PhiDeidentificationDialog</c>.</summary>
        private async Task PrepareAndOpenPhiDialogAsync()
        {
            try
            {
                _phiPreviewDataUrl = await JS.InvokeAsync<string?>(
                    "appInterop.captureCanvasDataUrl",
                    _canvas,
                    1400,
                    0.90);
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                DentalExceptionTelemetry.RecordWarning(nameof(Home), "phi_preview_capture", ex);
                _phiPreviewDataUrl = null;
            }

            if (!_disposed && !string.IsNullOrWhiteSpace(_phiPreviewDataUrl))
            {
                _phiDialogOpen = true;
            }
        }

        /// <summary>
        /// Permanently applies the clinician's confirmed redaction boxes / margin crop onto the active
        /// radiograph canvas (stripping all file metadata), updates the working image hash/dimensions,
        /// and stores any kept patient details strictly in RAM for the Clinical Summary Report.
        /// </summary>
        /// <param name="decision">Confirmed de-identification parameters from <c>PhiDeidentificationDialog</c>.</param>
        private async Task OnPhiDeidentificationAppliedAsync(PhiDeidentificationDecision decision)
        {
            _phiDialogOpen = false;
            _ephemeralPatient = decision.TemporaryPatient;

            if (_disposed || !_imageLoaded)
            {
                return;
            }

            var boxesPayload = decision.SelectedBoxes
                .Select(b => new { x1 = b.X1, y1 = b.Y1, x2 = b.X2, y2 = b.Y2 })
                .ToArray();
            object? cropPayload = decision.Mode == DeidentificationMode.CropMargins && decision.CropBounds is { } cb
                ? new { left = cb.Left, top = cb.Top, right = cb.Right, bottom = cb.Bottom }
                : null;

            try
            {
                var updated = await JS.InvokeAsync<JsDeidApplyResult>(
                    "phiDeidInterop.applyDeidentificationToCanvas",
                    _canvas,
                    boxesPayload,
                    cropPayload);

                if (_disposed || updated is null)
                {
                    return;
                }

                var dimensionsChanged = updated.Width != _imageWidth || updated.Height != _imageHeight;
                _imageWidth = updated.Width;
                _imageHeight = updated.Height;
                _currentImageHash = updated.ContentHash;

                // Step 1: Canvas PNG re-encoding always strips embedded PNG/JPEG file metadata chunks.
                _phiMetadataEntries = [];

                // Step 2: Retain any originally detected OCR regions that were neither redacted nor cropped away.
                _phiDetectedRegions = RadiographPhiDetector.ComputeRemainingRegionsAfterApply(
                    _phiDetectedRegions,
                    decision.Mode,
                    decision.SelectedBoxes,
                    decision.CropBounds);

                // Step 3: Mark de-identified and unlock Editor Mode only once zero unresolved patient-identifying regions remain.
                var previousHash = _currentImageHash;
                var remainingPhi = RadiographPhiDetector.EvaluateUnresolvedPhi(_phiDetectedRegions, _phiMetadataEntries);
                _isDeidentified = !remainingPhi.HasUnresolvedPhi;
                if (remainingPhi.HasUnresolvedPhi)
                {
                    _phiWarningDismissed = false;
                    _isEditMode = false;
                }
                else
                {
                    // Cache the redacted/cropped PNG under both the pre- and post-anonymization hashes
                    // so Pending Modifications and Share menu NEVER fall back to un-redacted file bytes.
                    await CacheDeidentifiedCanvasPngAsync(updated.ContentHash, previousHash);
                }

                // If outer margins were cropped after an earlier analysis, clear stale pre-crop contours so coordinates stay aligned.
                if (dimensionsChanged && _results.Count > 0)
                {
                    _isEditMode = false;
                    _originalResults = [];
                    _originalResultsByFdi = [];
                    _results = [];
                    _resultsByFdi = [];
                    _selectedFdi = null;
                }

                await RestoreSavedAnnotationsAsync(_currentImageHash);
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                DentalExceptionTelemetry.RecordError(nameof(Home), "apply_phi_redaction", ex);
                _errorMessage = ex.Message;
            }
        }

        /// <summary>Closes <c>PhiDeidentificationDialog</c> without modifying pixels while preserving any chosen ephemeral patient info.</summary>
        /// <param name="temporaryPatient">Optional ephemeral patient details kept for this session's report.</param>
        private void OnPhiDeidentificationSkipped(EphemeralPatientInfo? temporaryPatient)
        {
            _phiDialogOpen = false;
            _ephemeralPatient = temporaryPatient;
        }

        /// <summary>
        /// Dismisses the persistent unresolved-PHI warning for the active radiograph after the clinician
        /// confirms the detection is an OCR false positive, re-enabling Editor Mode without altering pixels.
        /// </summary>
        private void DismissPhiWarningAsFalsePositive()
        {
            _phiWarningDismissed = true;
        }

        /// <summary>
        /// Exports the active radiograph canvas as a clean, metadata-free PNG with an anonymized
        /// filename (<c>opg_deidentified_&lt;hash&gt;.png</c>) suitable for AI training datasets.
        /// </summary>
        private async Task ExportDeidentifiedPngAsync()
        {
            _shareMenuOpen = false;
            if (!_imageLoaded || _disposed)
            {
                return;
            }

            _errorMessage = null;
            var fileName = RadiographPhiDetector.BuildDeidentifiedFileName(_currentImageHash);
            try
            {
                var caps = await ShareExportService.GetCapabilitiesAsync();
                if (caps.CanSaveToFile)
                {
                    var pngBase64 = await JS.InvokeAsync<string?>("phiDeidInterop.exportCleanPng", _canvas, fileName, false);
                    if (string.IsNullOrWhiteSpace(pngBase64))
                    {
                        return;
                    }

                    var pngBytes = Convert.FromBase64String(pngBase64);
                    var saveResult = await ShareExportService.SavePngBytesAsync(pngBytes, fileName);
                    if (!saveResult.Succeeded && !saveResult.Cancelled && !string.IsNullOrWhiteSpace(saveResult.Detail))
                    {
                        _errorMessage = saveResult.Detail;
                    }
                }
                else
                {
                    await JS.InvokeAsync<string?>("phiDeidInterop.exportCleanPng", _canvas, fileName, true);
                }
            }
            catch (Exception ex) when (ex is JSException or FormatException or InvalidOperationException)
            {
                DentalExceptionTelemetry.RecordError(nameof(Home), "export_clean_png", ex);
                _errorMessage = ex.Message;
            }
        }

        /// <summary>Unsubscribes service events, suppresses finalization, and cleans up any active JS drawing session.</summary>
        public async ValueTask DisposeAsync()
        {
            _disposed = true;
            L.LanguageChanged -= OnLanguageChanged;
            AnnotationStore.StoreChanged -= OnAnnotationStoreChanged;
            AnnotationStore.OpenStudyRequested -= OnOpenStudyRequestedAsync;
            await DisposeDrawSessionAsync();
            _dotNetRef?.Dispose();
            GC.SuppressFinalize(this);
        }

        /// <summary>Filter modes for the odontogram and SVG overlay toolbar chips.</summary>
        private enum ToothFilter
        {
            /// <summary>Show all 32 teeth regardless of clinical status.</summary>
            All,
            /// <summary>Highlight only present teeth with one or more pathologies.</summary>
            Pathology,
            /// <summary>Highlight only present sound teeth with no pathologies.</summary>
            Sound,
            /// <summary>Highlight only absent (undetected/missing) tooth slots.</summary>
            Absent
        }
    }
}
