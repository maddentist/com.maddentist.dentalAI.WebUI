using System.Globalization;
using System.Security.Cryptography;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Pages
{
    /// <summary>
    /// Code-behind for the main DentalAI panoramic radiograph analysis workspace (<c>Home.razor</c>).
    /// Coordinates ONNX model preloading, radiograph loading &amp; SHA-256 identification, dual-model
    /// inference, pure-.NET SVG overlay rendering, 4-quadrant circular odontogram state,
    /// fullscreen-only Editor Mode (FDI reassignment, pathology toggling, manual contour tracing,
    /// anatomical auto-zoom), and automatic per-study persistence via <see cref="IRadiographAnnotationStore"/>.
    /// </summary>
    public partial class Home
    {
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

        /// <summary>
        /// Temporarily hides the contour and bounding box while inspecting a tooth in Editor Mode.
        /// Automatically resets to <c>false</c> whenever the selected tooth or mode changes.
        /// </summary>
        private bool _hideEditingOverlay;

        /// <summary>True while the interactive JS contour-drawing overlay is active for adding or redrawing a tooth.</summary>
        private bool _isDrawingContour;

        /// <summary>
        /// Explicit FDI slot targeted by the current drawing session (e.g., redrawing <c>"16"</c> or drawing selected
        /// absent tooth <c>"48"</c>). When <c>null</c> (Add tooth mode), the best absent FDI is inferred from contour position.
        /// </summary>
        private string? _drawingTargetFdi;

        /// <summary>
        /// FDI slot used solely to aim the initial anatomical zoom when clicking Add tooth without a pre-selected FDI.
        /// </summary>
        private string? _drawingZoomFdi;

        /// <summary>Current number of draft polygon vertices in the JS drawing session (drives Undo/Finish button states).</summary>
        private int _draftPointCount;

        /// <summary>User toggle controlling whether tooth segmentation polygons are visible on the SVG overlay.</summary>
        private bool _showContours = true;

        /// <summary>User toggle controlling whether axis-aligned bounding boxes are visible on the SVG overlay.</summary>
        private bool _showBoxes = true;

        /// <summary>User toggle controlling whether FDI label badges are visible on the SVG overlay.</summary>
        private bool _showLabels = true;

        /// <summary>Controls visibility of the Material 3 <c>RadiographBrowserDialog</c>.</summary>
        private bool _browserOpen;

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

        /// <summary>True only when fullscreen is active, edit mode is toggled on, and chart results exist.</summary>
        private bool IsEditorActive => IsFullscreen && _isEditMode && _results.Count > 0;

        /// <summary>True when at least one of the 32 FDI slots is currently Absent (available for adding a tooth).</summary>
        private bool HasAbsentTeeth => _results.Any(t => !t.IsPresent);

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
            ? ComputeBoxZoomScale(box, _isDrawingContour)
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

        /// <summary>
        /// Subscribes to language updates, annotation store changes, and pending-study reopen requests.
        /// </summary>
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
        /// Editor Mode, resets per-tooth overlay hiding, and disposes any active drawing session.
        /// </summary>
        protected override void OnParametersSet()
        {
            if (!IsFullscreen && _isEditMode)
            {
                _isEditMode = false;
                _hideEditingOverlay = false;
                if (_isDrawingContour)
                {
                    _isDrawingContour = false;
                    _drawingTargetFdi = null;
                    _drawingZoomFdi = null;
                    _draftPointCount = 0;
                    _ = DisposeDrawSessionAsync();
                }
            }
        }

        /// <summary>Re-renders the workspace when the active UI language changes.</summary>
        private void OnLanguageChanged() => InvokeAsync(StateHasChanged);

        /// <summary>Reconciles the active radiograph if its saved edits were discarded from the global Pending dialog.</summary>
        private void OnAnnotationStoreChanged() => _ = InvokeAsync(SyncCurrentRadiographFromStoreAsync);

        /// <summary>Marshals pending-study reopen requests from <c>MainLayout</c> onto the Blazor renderer thread.</summary>
        private Task OnOpenStudyRequestedAsync(string imageHash) =>
            InvokeAsync(() => OpenPendingStudyAsync(imageHash));

        /// <summary>
        /// Reloads a previously modified study from <see cref="IRadiographAnnotationStore"/> by its SHA-256 hash
        /// and paints it onto the workspace canvas along with its restored edits.
        /// </summary>
        /// <param name="imageHash">Unique SHA-256 hash of the pending study to reopen.</param>
        private async Task OpenPendingStudyAsync(string imageHash)
        {
            if (_busy || string.IsNullOrWhiteSpace(imageHash)) return;

            _browserOpen = false;
            _errorMessage = null;
            _busy = true;
            try
            {
                await UpdateProgressAsync(L["Progress_LoadingRadiograph"]);
                var picked = await AnnotationStore.LoadRadiographAsync(imageHash);
                if (picked is null)
                {
                    // File may have been moved/deleted on disk or saved before SourcePath/Blob caching existed.
                    _errorMessage = L["Pending_CouldNotReopenFile"];
                    return;
                }

                await OnBrowserImageSelectedAsync(picked);
            }
            catch (Exception ex)
            {
                _errorMessage = ex.Message;
                Console.WriteLine(_errorMessage);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
                StateHasChanged();
            }
        }

        /// <summary>
        /// Checks whether the currently displayed radiograph's persisted record was deleted externally
        /// (e.g., via Discard in the Pending Modifications dialog) and reverts the on-screen chart if so.
        /// </summary>
        private async Task SyncCurrentRadiographFromStoreAsync()
        {
            if (string.IsNullOrWhiteSpace(_currentImageHash) || !HasModifications || _originalResults.Count == 0)
            {
                return;
            }

            var stored = await AnnotationStore.GetAsync(_currentImageHash);
            if (stored is null)
            {
                _results = _originalResults.Select(t => t with { IsModified = false }).ToList();
                _resultsByFdi = _results.ToDictionary(t => t.Fdi);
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
        /// <param name="fdi">Clicked FDI tooth code.</param>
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

        /// <summary>
        /// Estimates the SVG pill width needed for a tooth's FDI badge, adding room for the modified
        /// indicator dot when <paramref name="isModified"/> is true.
        /// </summary>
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

        /// <summary>
        /// Updates the busy pill text and yields briefly so the browser can paint the updated scrim
        /// before synchronous WebAssembly/WebGPU work blocks the UI thread.
        /// </summary>
        private async Task UpdateProgressAsync(string message)
        {
            _busyMessage = message;
            StateHasChanged();
            await Task.Delay(30);
        }

        /// <summary>
        /// On first render, initializes localization and preloads both ONNX models.
        /// On subsequent renders, attaches or disposes the JS contour-drawing session whenever
        /// <see cref="_isDrawingContour"/> toggles the <c>&lt;svg @ref="_drawSvg"&gt;</c> element in the DOM.
        /// </summary>
        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                await L.InitializeAsync();

                if (InferenceService.IsLoaded)
                {
                    _busyMessage = null;
                    StateHasChanged();
                }
                else
                {
                    _busy = true;
                    try
                    {
                        await InferenceService.EnsureModelsLoadedAsync(UpdateProgressAsync);
                    }
                    catch (Exception ex)
                    {
                        _errorMessage = ex.Message;
                        Console.WriteLine(_errorMessage);
                    }
                    finally
                    {
                        _busy = false;
                        _busyMessage = null;
                        StateHasChanged();
                    }
                }
            }

            // Synchronize the JS pointer-drawing session with the presence of _drawSvg in the DOM.
            if (_isDrawingContour && _drawSession is null && _imageWidth > 0 && _imageHeight > 0)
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

        /// <summary>
        /// Loads a radiograph selected from the folder browser, native WinUI picker, or pending list:
        /// resets prior chart state, computes its SHA-256 content hash, paints it onto the canvas,
        /// and automatically restores any saved clinician edits associated with that hash.
        /// </summary>
        private async Task OnBrowserImageSelectedAsync(PickedRadiograph picked)
        {
            ResetChartState();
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
                }
            }
            catch (Exception ex)
            {
                ApplyLoadedDimensions(null);
                _currentImageHash = null;
                _currentFileName = null;
                _currentSourcePath = null;
                _errorMessage = ex.Message;
                Console.WriteLine(_errorMessage);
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
                Console.WriteLine(_errorMessage);
            }
        }

        /// <summary>
        /// Handles selection from the hidden HTML <c>&lt;input type="file"&gt;</c> fallback on WebAssembly,
        /// relying on <c>yoloInterop.drawFileToCanvas</c> to compute the SHA-256 hash and paint the canvas.
        /// </summary>
        private async Task OnFileSelected()
        {
            _browserOpen = false;
            ResetChartState();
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
                }
            }
            catch (Exception ex)
            {
                ApplyLoadedDimensions(null);
                _errorMessage = ex.Message;
                Console.WriteLine(_errorMessage);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
            }
        }

        /// <summary>Clears all chart results, selection, filter, and editor/drawing state before loading a new X-ray.</summary>
        private void ResetChartState()
        {
            _isEditMode = false;
            _hideEditingOverlay = false;
            _isDrawingContour = false;
            _drawingTargetFdi = null;
            _drawingZoomFdi = null;
            _draftPointCount = 0;
            _ = DisposeDrawSessionAsync();
            _originalResults = [];
            _originalResultsByFdi = [];
            _results = [];
            _resultsByFdi = [];
            _filter = ToothFilter.All;
            _selectedFdi = null;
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
            _isDrawingContour = false;
            _drawingTargetFdi = null;
            _drawingZoomFdi = null;
            _draftPointCount = 0;
            await DisposeDrawSessionAsync();
            _selectedFdi = null;
            _errorMessage = null;
            try
            {
                var fresh = await InferenceService.AnalyzeRadiographAsync(_canvas, UpdateProgressAsync);
                _originalResults = fresh;
                _originalResultsByFdi = fresh.ToDictionary(t => t.Fdi);
                _results = fresh;
                _resultsByFdi = fresh.ToDictionary(t => t.Fdi);

                // Fresh inference replaces any prior manual overrides for this radiograph.
                if (!string.IsNullOrWhiteSpace(_currentImageHash))
                {
                    await AnnotationStore.DeleteAsync(_currentImageHash);
                }
            }
            catch (Exception ex)
            {
                _errorMessage = ex.Message;
                Console.WriteLine(_errorMessage);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
            }
        }

        /// <summary>
        /// Toggles fullscreen Editor Mode on or off, re-enabling auto-zoom when entering and cleanly
        /// aborting any in-progress contour draft when exiting.
        /// </summary>
        private async Task ToggleEditModeAsync()
        {
            if (!IsFullscreen || _results.Count == 0) return;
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

        /// <summary>
        /// Enters contour-drawing mode from the toolbar "Add tooth" button.
        /// If an Absent tooth is already selected, targets it directly; otherwise clears selection and
        /// zooms to the most logical anatomical missing-tooth gap while inferring the final FDI from the traced location.
        /// </summary>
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
                _drawingZoomFdi = PickMostLogicalMissingFdi();
            }
            _draftPointCount = 0;
            _editorZoomEnabled = true;
            _isDrawingContour = true;
        }

        /// <summary>
        /// Enters contour-drawing mode targeting a specific FDI slot (either drawing a missing tooth
        /// or redrawing an existing tooth's contour) and zooms onto its actual or estimated position.
        /// </summary>
        /// <param name="fdi">Target FDI tooth code.</param>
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
            try
            {
                _dotNetRef ??= DotNetObjectReference.Create(this);
                _drawSession = await JS.InvokeAsync<IJSObjectReference?>(
                    "contourDrawInterop.startSession",
                    _drawSvg,
                    _imageWidth,
                    _imageHeight,
                    _dotNetRef);
            }
            catch (JSException)
            {
                _isDrawingContour = false;
                _drawingTargetFdi = null;
                _draftPointCount = 0;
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
                catch (JSException)
                {
                    // Ignore cleanup errors during navigation or WebView shutdown.
                }
            }
        }

        /// <summary>Removes the last clicked vertex from the active contour draft via JS interop.</summary>
        private async Task UndoDraftPointAsync()
        {
            if (_drawSession is null) return;
            try
            {
                await _drawSession.InvokeVoidAsync("undoPoint");
            }
            catch (JSException)
            {
                // Ignore interop errors.
            }
        }

        /// <summary>Closes and commits the current point-by-point contour draft via JS interop.</summary>
        private async Task FinishDraftContourAsync()
        {
            if (_drawSession is null) return;
            try
            {
                await _drawSession.InvokeAsync<bool>("finish");
            }
            catch (JSException)
            {
                // Ignore interop errors.
            }
        }

        /// <summary>Cancels contour drawing, clears target state, and disposes the JS drawing session.</summary>
        private async Task CancelContourDrawingAsync()
        {
            _isDrawingContour = false;
            _drawingTargetFdi = null;
            _drawingZoomFdi = null;
            _draftPointCount = 0;
            await DisposeDrawSessionAsync();
        }

        /// <summary>
        /// JS callback updating <see cref="_draftPointCount"/> whenever a vertex is added or undone
        /// so the Undo and Finish toolbar buttons stay accurately enabled.
        /// </summary>
        [JSInvokable]
        public void OnDraftPointCountChanged(int count)
        {
            if (_draftPointCount != count)
            {
                _draftPointCount = count;
                StateHasChanged();
            }
        }

        /// <summary>JS callback invoked when the user presses Escape during contour drawing.</summary>
        [JSInvokable]
        public async Task OnContourCancelled()
        {
            await CancelContourDrawingAsync();
            await InvokeAsync(StateHasChanged);
        }

        /// <summary>
        /// JS callback invoked when the user finishes tracing a tooth contour.
        /// Clamps polygon coordinates to image bounds, derives the axis-aligned bounding box from
        /// the polygon min/max extents, resolves the target FDI (explicit or position-inferred),
        /// selects and zooms onto the new tooth, and persists the updated study immediately.
        /// </summary>
        /// <param name="rawPoints">Finalized contour vertices in native radiograph pixel coordinates.</param>
        [JSInvokable]
        public async Task OnContourCompleted(List<Point2D> rawPoints)
        {
            var targetFdi = _drawingTargetFdi;
            await CancelContourDrawingAsync();

            if (!IsEditorActive || rawPoints is null || rawPoints.Count < 3 || _imageWidth <= 0 || _imageHeight <= 0)
            {
                await InvokeAsync(StateHasChanged);
                return;
            }

            // Step 1: Clamp every vertex to valid native radiograph image bounds.
            var polygon = rawPoints
                .Select(p => new Point2D(
                    Math.Clamp(p.X, 0f, _imageWidth),
                    Math.Clamp(p.Y, 0f, _imageHeight)))
                .ToList();

            // Step 2: Derive the axis-aligned bounding box directly from the contour's extremes.
            float x1 = polygon.Min(p => p.X);
            float y1 = polygon.Min(p => p.Y);
            float x2 = polygon.Max(p => p.X);
            float y2 = polygon.Max(p => p.Y);

            // Reject degenerate micro-polygons (< 4px wide or tall).
            if (x2 - x1 < 4f || y2 - y1 < 4f)
            {
                await InvokeAsync(StateHasChanged);
                return;
            }

            // Step 3: Resolve target FDI — use explicit target if set, otherwise infer from contour centroid.
            var resolvedFdi = !string.IsNullOrWhiteSpace(targetFdi) && _resultsByFdi.ContainsKey(targetFdi)
                ? targetFdi
                : SuggestBestAbsentFdi((x1 + x2) * 0.5f, (y1 + y2) * 0.5f);

            if (string.IsNullOrWhiteSpace(resolvedFdi) || !_resultsByFdi.TryGetValue(resolvedFdi, out var existing))
            {
                await InvokeAsync(StateHasChanged);
                return;
            }

            // Step 4: Preserve existing pathologies when redrawing a present tooth; new teeth start Sound.
            IReadOnlyList<ToothPathology> pathologies = existing.IsPresent ? existing.Pathologies : [];
            bool isSound = pathologies.Count == 0;
            string status = isSound
                ? "Sound"
                : string.Join(", ", pathologies.Select(p => p.IsManual ? p.Name : $"{p.Name} ({p.Score:P0})"));

            var updated = new ToothResult(
                Fdi: resolvedFdi,
                Status: status,
                IsPresent: true,
                IsSound: isSound,
                ToothScore: 1f,
                X1: x1,
                Y1: y1,
                X2: x2,
                Y2: y2,
                Polygon: polygon,
                Pathologies: pathologies,
                IsModified: true,
                IsManualContour: true);

            // Step 5: Select the new/redrawn tooth, zoom onto it, and persist to storage.
            _selectedFdi = resolvedFdi;
            _hideEditingOverlay = false;
            _editorZoomEnabled = true;
            await ApplyUpdatedToothAsync(updated);
            await InvokeAsync(StateHasChanged);
        }

        /// <summary>
        /// Infers the most plausible absent FDI tooth number for a newly drawn contour centered at
        /// (<paramref name="cx"/>, <paramref name="cy"/>) by determining its quadrant relative to the
        /// detected arch midline/occlusal plane and picking the absent tooth rank closest to the normalized distance.
        /// </summary>
        private string? SuggestBestAbsentFdi(float cx, float cy)
        {
            var absent = _results.Where(t => !t.IsPresent).Select(t => t.Fdi).ToHashSet();
            if (absent.Count == 0) return null;

            // Estimate midline X and occlusal Y from existing detected teeth (falling back to image center).
            var presentWithGeom = _results.Where(t => t.IsPresent && t.HasGeometry).ToList();
            float midX = presentWithGeom.Count >= 4
                ? presentWithGeom.Average(t => (t.X1 + t.X2) * 0.5f)
                : _imageWidth * 0.5f;
            float midY = presentWithGeom.Count >= 4
                ? presentWithGeom.Average(t => (t.Y1 + t.Y2) * 0.5f)
                : _imageHeight * 0.5f;

            bool isRightSide = cx < midX; // Patient's anatomical right appears on the viewer's left.
            bool isUpper = cy < midY;

            // Candidate FDI codes in the target quadrant ordered from central incisor (1) to wisdom tooth (8).
            string[] quadrantFromMidline = (isUpper, isRightSide) switch
            {
                (true, true) => ["11", "12", "13", "14", "15", "16", "17", "18"],
                (true, false) => ["21", "22", "23", "24", "25", "26", "27", "28"],
                (false, true) => ["41", "42", "43", "44", "45", "46", "47", "48"],
                (false, false) => ["31", "32", "33", "34", "35", "36", "37", "38"]
            };

            var absentInQuadrant = quadrantFromMidline.Where(absent.Contains).ToList();
            if (absentInQuadrant.Count > 0)
            {
                float halfSpan = MathF.Max(1f, isRightSide ? midX : (_imageWidth - midX));
                float normDist = Math.Clamp(MathF.Abs(cx - midX) / halfSpan, 0f, 1f);
                // Panoramic dentition typically spans ~4% to ~82% of the half-image width from the midline.
                float estimatedRank = 1f + Math.Clamp((normDist - 0.04f) / 0.78f, 0f, 1f) * 7f;
                return absentInQuadrant
                    .OrderBy(fdi => MathF.Abs((fdi[1] - '0') - estimatedRank))
                    .First();
            }

            // Fallback if the target quadrant already has all 8 teeth occupied.
            return absent.OrderBy(f => f, StringComparer.Ordinal).First();
        }

        /// <summary>Toggles between zoomed tooth focus and full panoramic view inside Editor Mode.</summary>
        private void ToggleEditorZoom() => _editorZoomEnabled = !_editorZoomEnabled;

        /// <summary>
        /// Determines the bounding box in native image coordinates to focus on when zoomed in Editor Mode:
        /// uses actual geometry when editing/redrawing a present tooth, or an anatomically estimated box
        /// when adding/drawing an undetected tooth.
        /// </summary>
        private (float X1, float Y1, float X2, float Y2)? GetZoomTargetBox()
        {
            if (_imageWidth <= 0 || _imageHeight <= 0) return null;

            if (_isDrawingContour)
            {
                var focusFdi = _drawingTargetFdi ?? _drawingZoomFdi ?? PickMostLogicalMissingFdi();
                if (string.IsNullOrWhiteSpace(focusFdi)) return null;

                if (_resultsByFdi.TryGetValue(focusFdi, out var existing) && existing.IsPresent && existing.HasGeometry)
                {
                    return (existing.X1, existing.Y1, existing.X2, existing.Y2);
                }

                return EstimateAnatomicalToothBox(focusFdi);
            }

            if (SelectedTooth is { IsPresent: true, HasGeometry: true } tooth)
            {
                return (tooth.X1, tooth.Y1, tooth.X2, tooth.Y2);
            }

            return null;
        }

        /// <summary>
        /// Computes a dynamic zoom magnification scale tailored to the target box dimensions.
        /// Drawing mode uses slightly wider framing (<c>2.0x..3.2x</c>) than inspection mode (<c>2.2x..4.0x</c>)
        /// so the clinician has room around the crown, root apex, and neighboring teeth while tracing.
        /// </summary>
        private float ComputeBoxZoomScale((float X1, float Y1, float X2, float Y2) box, bool forDrawing)
        {
            if (_imageWidth <= 0 || _imageHeight <= 0) return 1f;
            float bw = MathF.Max(1f, box.X2 - box.X1) / _imageWidth;
            float bh = MathF.Max(1f, box.Y2 - box.Y1) / _imageHeight;

            if (forDrawing)
            {
                float drawScaleH = 0.40f / MathF.Max(bh, 0.06f);
                float drawScaleW = 0.28f / MathF.Max(bw, 0.03f);
                return Math.Clamp(MathF.Min(drawScaleH, drawScaleW), 2.0f, 3.2f);
            }

            float scaleH = 0.50f / MathF.Max(bh, 0.06f);
            float scaleW = 0.35f / MathF.Max(bw, 0.03f);
            return Math.Clamp(MathF.Min(scaleH, scaleW), 2.2f, 4.0f);
        }

        /// <summary>
        /// Builds the inline CSS style for <c>.radiograph-media</c>, emitting the natural aspect-ratio
        /// variables (<c>--img-w</c>, <c>--img-h</c>) and, when zoomed, an edge-clamped
        /// <c>scale() translate()</c> transform centered on the target tooth.
        /// </summary>
        private string BuildRadiographMediaStyle()
        {
            if (_imageWidth <= 0 || _imageHeight <= 0) return string.Empty;

            var baseVars = $"--img-w: {_imageWidth}; --img-h: {_imageHeight};";
            if (!IsZoomedOnTooth || GetZoomTargetBox() is not { } box)
            {
                return baseVars;
            }

            float scale = ComputeBoxZoomScale(box, _isDrawingContour);
            float nx = ((box.X1 + box.X2) * 0.5f) / _imageWidth;
            // Bias slightly toward the crown/badge when inspecting; center evenly when tracing.
            float ny = _isDrawingContour
                ? ((box.Y1 + box.Y2) * 0.5f) / _imageHeight
                : (box.Y1 * 0.54f + box.Y2 * 0.46f) / _imageHeight;

            // Clamp pan offsets so zooming near radiograph borders never pulls empty canvas margin into view.
            float maxPan = (0.5f - (0.5f / scale)) * 100f;
            float tx = Math.Clamp((0.5f - nx) * 100f, -maxPan, maxPan);
            float ty = Math.Clamp((0.5f - ny) * 100f, -maxPan, maxPan);

            return $"{baseVars} transform: scale({F(scale)}) translate({F(tx)}%, {F(ty)}%);";
        }

        /// <summary>
        /// Selects the most plausible undetected tooth to zoom toward when the user clicks "Add tooth"
        /// without pre-selecting an absent FDI slot: prioritizes interior arch gaps bounded on both sides,
        /// then non-wisdom teeth adjacent to detected teeth, then any adjacent absent tooth.
        /// </summary>
        private string? PickMostLogicalMissingFdi()
        {
            if (SelectedTooth is { IsPresent: false } selectedAbsent)
            {
                return selectedAbsent.Fdi;
            }

            var absentList = _results.Where(t => !t.IsPresent).Select(t => t.Fdi).ToList();
            if (absentList.Count == 0) return null;

            bool HasNeighbor(string fdi, int delta)
            {
                int rank = (fdi[1] - '0') + delta;
                if (rank < 1 || rank > 8) return false;
                var neighbor = $"{fdi[0]}{rank}";
                return _resultsByFdi.TryGetValue(neighbor, out var t) && t.IsPresent && t.HasGeometry;
            }

            // Priority 1: Interior arch gap bounded by detected teeth on both mesial and distal sides.
            var interiorGap = absentList.FirstOrDefault(fdi => HasNeighbor(fdi, -1) && HasNeighbor(fdi, 1));
            if (interiorGap is not null) return interiorGap;

            // Priority 2: Non-wisdom missing tooth adjacent to a detected tooth.
            var adjacentNonWisdom = absentList.FirstOrDefault(fdi =>
                fdi[1] != '8' && (HasNeighbor(fdi, -1) || HasNeighbor(fdi, 1)));
            if (adjacentNonWisdom is not null) return adjacentNonWisdom;

            // Priority 3: Any missing tooth adjacent to a detected tooth (e.g., wisdom tooth next to molar 7).
            var adjacentAny = absentList.FirstOrDefault(fdi => HasNeighbor(fdi, -1) || HasNeighbor(fdi, 1));
            if (adjacentAny is not null) return adjacentAny;

            return absentList[0];
        }

        /// <summary>
        /// Estimates the anatomical bounding box of an undetected tooth <paramref name="fdi"/> on the
        /// current panoramic radiograph using detected teeth in the same quadrant (interpolation/extrapolation),
        /// opposing/contralateral arch symmetry, or a fallback standard panoramic coordinate grid.
        /// </summary>
        private (float X1, float Y1, float X2, float Y2) EstimateAnatomicalToothBox(string fdi)
        {
            char q = fdi[0];
            int targetRank = fdi[1] - '0';
            bool isUpper = q is '1' or '2';
            bool isRightSide = q is '1' or '4'; // Patient's right = viewer's left.
            float dir = isRightSide ? -1f : 1f; // Horizontal direction moving distally (rank 1 -> 8).

            var allGeom = _results.Where(t => t.IsPresent && t.HasGeometry).ToList();
            float avgW = allGeom.Count > 0 ? allGeom.Average(t => t.X2 - t.X1) : _imageWidth * 0.048f;
            float avgH = allGeom.Count > 0 ? allGeom.Average(t => t.Y2 - t.Y1) : _imageHeight * 0.21f;

            // Estimate panoramic midline X from the gap between right-side and left-side detected teeth.
            var rightTeeth = allGeom.Where(t => t.Fdi[0] is '1' or '4').ToList();
            var leftTeeth = allGeom.Where(t => t.Fdi[0] is '2' or '3').ToList();
            float midX = rightTeeth.Count > 0 && leftTeeth.Count > 0
                ? (rightTeeth.Max(t => t.X2) + leftTeeth.Min(t => t.X1)) * 0.5f
                : (allGeom.Count >= 4 ? allGeom.Average(t => (t.X1 + t.X2) * 0.5f) : _imageWidth * 0.5f);

            var sameQ = allGeom
                .Where(t => t.Fdi[0] == q)
                .Select(t => (
                    Rank: t.Fdi[1] - '0',
                    Cx: (t.X1 + t.X2) * 0.5f,
                    Cy: (t.Y1 + t.Y2) * 0.5f,
                    W: t.X2 - t.X1,
                    H: t.Y2 - t.Y1))
                .OrderBy(t => t.Rank)
                .ToList();

            float cx, cy, w = avgW, h = avgH;

            if (sameQ.Count > 0)
            {
                var mesial = sameQ.Where(t => t.Rank < targetRank).OrderByDescending(t => t.Rank).FirstOrDefault();
                var distal = sameQ.Where(t => t.Rank > targetRank).OrderBy(t => t.Rank).FirstOrDefault();

                if (mesial.Rank > 0 && distal.Rank > 0)
                {
                    // Case 1: Bounded on both sides -> exact linear interpolation between mesial and distal neighbors.
                    float frac = (targetRank - mesial.Rank) / (float)(distal.Rank - mesial.Rank);
                    cx = mesial.Cx + (distal.Cx - mesial.Cx) * frac;
                    cy = mesial.Cy + (distal.Cy - mesial.Cy) * frac;
                    w = (mesial.W + distal.W) * 0.5f;
                    h = (mesial.H + distal.H) * 0.5f;
                }
                else
                {
                    // Case 2: One-sided -> extrapolate along the quadrant's observed inter-tooth spacing.
                    var anchor = mesial.Rank > 0 ? mesial : distal;
                    float stepX = avgW * 0.92f;
                    float stepY = 0f;
                    if (sameQ.Count >= 2)
                    {
                        var first = sameQ[0];
                        var last = sameQ[^1];
                        int span = last.Rank - first.Rank;
                        if (span > 0)
                        {
                            float rawStepX = MathF.Abs(last.Cx - first.Cx) / span;
                            stepX = Math.Clamp(rawStepX, avgW * 0.65f, avgW * 1.35f);
                            stepY = Math.Clamp((last.Cy - first.Cy) / span, -avgH * 0.12f, avgH * 0.12f);
                        }
                    }

                    int rankDelta = targetRank - anchor.Rank;
                    cx = anchor.Cx + dir * stepX * rankDelta;
                    cy = anchor.Cy + stepY * rankDelta;
                    w = anchor.W;
                    h = anchor.H;
                }
            }
            else
            {
                // Case 3: Quadrant is empty -> mirror contralateral or opposing-arch tooth, else use panoramic grid.
                char opposingQ = q switch { '1' => '4', '4' => '1', '2' => '3', _ => '2' };
                char contraQ = q switch { '1' => '2', '2' => '1', '4' => '3', _ => '4' };

                var opposing = _resultsByFdi.TryGetValue($"{opposingQ}{targetRank}", out var opp) && opp.IsPresent && opp.HasGeometry
                    ? opp
                    : null;
                var contra = _resultsByFdi.TryGetValue($"{contraQ}{targetRank}", out var con) && con.IsPresent && con.HasGeometry
                    ? con
                    : null;

                var sameArch = allGeom.Where(t => (t.Fdi[0] is '1' or '2') == isUpper).ToList();

                cx = opposing is not null
                    ? (opposing.X1 + opposing.X2) * 0.5f
                    : contra is not null
                        ? midX + (midX - (contra.X1 + contra.X2) * 0.5f)
                        : midX + dir * _imageWidth * (0.04f + (targetRank - 1) * 0.052f);

                cy = contra is not null
                    ? (contra.Y1 + contra.Y2) * 0.5f
                    : sameArch.Count > 0
                        ? sameArch.Average(t => (t.Y1 + t.Y2) * 0.5f)
                        : _imageHeight * (isUpper ? 0.38f : 0.64f);
            }

            // Clamp the estimated box cleanly inside native image boundaries.
            float halfW = MathF.Max(10f, w * 0.5f);
            float halfH = MathF.Max(10f, h * 0.5f);
            cx = Math.Clamp(cx, halfW, _imageWidth - halfW);
            cy = Math.Clamp(cy, halfH, _imageHeight - halfH);

            return (cx - halfW, cy - halfH, cx + halfW, cy + halfH);
        }

        /// <summary>
        /// Toggles the selected tooth between Present and Absent in Editor Mode.
        /// Re-enabling a tooth that existed in <see cref="_originalResults"/> restores its AI geometry;
        /// enabling an originally absent tooth creates a chart-only Present/Sound entry until a contour is drawn.
        /// </summary>
        private async Task ToggleSelectedPresentAsync(bool makePresent)
        {
            if (!IsEditorActive || SelectedTooth is not { } current || current.IsPresent == makePresent)
            {
                return;
            }

            ToothResult updated;
            if (!makePresent)
            {
                updated = CreateAbsentTooth(current.Fdi);
            }
            else if (_originalResultsByFdi.TryGetValue(current.Fdi, out var orig) && orig.IsPresent)
            {
                updated = orig with { Pathologies = [], IsSound = true, Status = "Sound" };
            }
            else
            {
                updated = new ToothResult(
                    Fdi: current.Fdi,
                    Status: "Sound",
                    IsPresent: true,
                    IsSound: true,
                    ToothScore: 1f,
                    X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
                    Polygon: [],
                    Pathologies: []);
            }

            await ApplyUpdatedToothAsync(updated);
        }

        /// <summary>
        /// Adds or removes a single <see cref="PathologyKind"/> on the selected Present tooth.
        /// If re-enabling a pathology originally inferred by AI on the same geometry, restores its
        /// original AI confidence score; otherwise adds it with <c>IsManual = true</c>.
        /// </summary>
        private async Task ToggleSelectedPathologyAsync(PathologyKind kind)
        {
            if (!IsEditorActive || SelectedTooth is not { IsPresent: true } current)
            {
                return;
            }

            var nextPathologies = current.Pathologies.ToList();
            var existingIdx = nextPathologies.FindIndex(p => p.Kind == kind);

            if (existingIdx >= 0)
            {
                nextPathologies.RemoveAt(existingIdx);
            }
            else
            {
                var origPath = _originalResultsByFdi.TryGetValue(current.Fdi, out var orig)
                    && SameGeometry(current, orig)
                    ? orig.Pathologies.FirstOrDefault(p => p.Kind == kind)
                    : null;

                nextPathologies.Add(origPath ?? new ToothPathology(
                    Kind: kind,
                    Name: GetDefaultPathologyName(kind),
                    Score: 1.0f,
                    IsManual: true));
            }

            bool isSound = nextPathologies.Count == 0;
            string status = isSound
                ? "Sound"
                : string.Join(", ", nextPathologies.Select(p => p.IsManual ? p.Name : $"{p.Name} ({p.Score:P0})"));

            var updated = current with
            {
                IsSound = isSound,
                Status = status,
                Pathologies = nextPathologies
            };

            await ApplyUpdatedToothAsync(updated);
        }

        /// <summary>
        /// Reassigns the selected Present tooth to a new FDI slot chosen in the editor dropdown.
        /// Moves geometry/pathologies to an empty slot (marking the old slot Absent), or swaps both
        /// teeth cleanly if the destination slot is already occupied, then keeps selection on the moved tooth.
        /// </summary>
        private async Task OnReassignFdiChangedAsync(ChangeEventArgs e)
        {
            if (!IsEditorActive || SelectedTooth is not { IsPresent: true } source)
            {
                return;
            }

            var targetFdi = e.Value?.ToString();
            if (string.IsNullOrWhiteSpace(targetFdi)
                || string.Equals(targetFdi, source.Fdi, StringComparison.Ordinal)
                || !_resultsByFdi.TryGetValue(targetFdi, out var target))
            {
                return;
            }

            var movedToTarget = source with { Fdi = targetFdi };
            var placedAtSource = target.IsPresent
                ? target with { Fdi = source.Fdi }
                : CreateAbsentTooth(source.Fdi);

            var updatedList = _results
                .Select(t => t.Fdi == source.Fdi
                    ? placedAtSource
                    : t.Fdi == targetFdi
                        ? movedToTarget
                        : t)
                .ToList();

            _results = RecomputeModifiedFlags(updatedList);
            _resultsByFdi = _results.ToDictionary(t => t.Fdi);
            _selectedFdi = targetFdi;
            _hideEditingOverlay = false;

            await PersistAnnotationsAsync();
        }

        /// <summary>Reverts only the currently selected tooth slot back to its baseline AI inference state.</summary>
        private async Task ResetSelectedToothAsync()
        {
            if (!IsEditorActive
                || SelectedTooth is not { IsModified: true } current
                || !_originalResultsByFdi.TryGetValue(current.Fdi, out var orig))
            {
                return;
            }

            await ApplyUpdatedToothAsync(orig with { IsModified = false });
        }

        /// <summary>Reverts all 32 teeth back to the baseline AI inference and deletes the stored study record.</summary>
        private async Task ResetAllEditsAsync()
        {
            if (_originalResults.Count == 0) return;

            _results = _originalResults.Select(t => t with { IsModified = false }).ToList();
            _resultsByFdi = _results.ToDictionary(t => t.Fdi);

            if (!string.IsNullOrWhiteSpace(_currentImageHash))
            {
                await AnnotationStore.DeleteAsync(_currentImageHash);
            }
        }

        /// <summary>
        /// Replaces a single tooth entry in <see cref="_results"/>, recomputes diff flags against
        /// <see cref="_originalResultsByFdi"/>, and persists the updated study.
        /// </summary>
        private async Task ApplyUpdatedToothAsync(ToothResult updated)
        {
            var updatedList = _results
                .Select(t => t.Fdi == updated.Fdi ? updated : t)
                .ToList();

            _results = RecomputeModifiedFlags(updatedList);
            _resultsByFdi = _results.ToDictionary(t => t.Fdi);

            await PersistAnnotationsAsync();
        }

        /// <summary>
        /// Restores saved baseline and edited chart results for <paramref name="imageHash"/> when reopening
        /// a previously edited radiograph, and backfills <c>SourcePath</c> for older saved records.
        /// </summary>
        private async Task RestoreSavedAnnotationsAsync(string? imageHash)
        {
            if (string.IsNullOrWhiteSpace(imageHash)) return;

            var saved = await AnnotationStore.GetAsync(imageHash);
            if (saved is null || saved.Results.Count == 0) return;

            _originalResults = saved.OriginalResults.Count > 0 ? saved.OriginalResults : saved.Results;
            _originalResultsByFdi = _originalResults.ToDictionary(t => t.Fdi);
            _results = RecomputeModifiedFlags(saved.Results);
            _resultsByFdi = _results.ToDictionary(t => t.Fdi);

            // Backfill SourcePath for records saved prior to direct pending-study reopen support.
            if (string.IsNullOrWhiteSpace(saved.SourcePath) && !string.IsNullOrWhiteSpace(_currentSourcePath))
            {
                await AnnotationStore.SaveAsync(saved with { SourcePath = _currentSourcePath });
            }
        }

        /// <summary>
        /// Saves the full <see cref="RadiographRecord"/> when modifications exist, or deletes the stored
        /// record when all edits have been reverted back to the baseline AI inference.
        /// </summary>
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

        /// <summary>
        /// Re-evaluates <see cref="ToothResult.IsModified"/> for every tooth by comparing against
        /// <see cref="_originalResultsByFdi"/>, so manually undoing an edit clears its Modified badge automatically.
        /// </summary>
        private List<ToothResult> RecomputeModifiedFlags(IReadOnlyList<ToothResult> items)
        {
            var list = new List<ToothResult>(items.Count);
            foreach (var item in items)
            {
                bool modified = _originalResultsByFdi.TryGetValue(item.Fdi, out var orig)
                    ? IsToothModified(item, orig)
                    : item.IsModified;
                list.Add(item with { IsModified = modified });
            }
            return list;
        }

        /// <summary>Returns true if presence, geometry/contour, or the set of pathology kinds differs from baseline.</summary>
        private static bool IsToothModified(ToothResult current, ToothResult original)
        {
            if (current.IsPresent != original.IsPresent) return true;
            if (!current.IsPresent) return false;
            if (!SameGeometry(current, original)) return true;

            var currentKinds = current.Pathologies.Select(p => p.Kind).ToHashSet();
            var originalKinds = original.Pathologies.Select(p => p.Kind).ToHashSet();
            return !currentKinds.SetEquals(originalKinds);
        }

        /// <summary>Compares manual-contour origin, bounding-box extents (within 0.5px), and vertex count.</summary>
        private static bool SameGeometry(ToothResult a, ToothResult b) =>
            a.IsManualContour == b.IsManualContour
            && MathF.Abs(a.X1 - b.X1) < 0.5f
            && MathF.Abs(a.Y1 - b.Y1) < 0.5f
            && MathF.Abs(a.X2 - b.X2) < 0.5f
            && MathF.Abs(a.Y2 - b.Y2) < 0.5f
            && a.Polygon.Count == b.Polygon.Count;

        /// <summary>Constructs an empty Absent <see cref="ToothResult"/> for the specified FDI slot.</summary>
        private static ToothResult CreateAbsentTooth(string fdi) => new(
            Fdi: fdi,
            Status: "Absent",
            IsPresent: false,
            IsSound: false,
            ToothScore: 0f,
            X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
            Polygon: [],
            Pathologies: []);

        /// <summary>Maps a <see cref="PathologyKind"/> to its neutral English serialization name.</summary>
        private static string GetDefaultPathologyName(PathologyKind kind) => kind switch
        {
            PathologyKind.Impacted => "Impacted",
            PathologyKind.Caries => "Caries",
            PathologyKind.PeriapicalLesion => "Periapical Lesion",
            PathologyKind.DeepCaries => "Deep Caries",
            _ => kind.ToString()
        };

        /// <summary>Computes a lowercase 64-character SHA-256 hex digest matching JS <c>crypto.subtle.digest</c>.</summary>
        private static string ComputeSha256Hex(byte[] bytes) =>
            Convert.ToHexStringLower(SHA256.HashData(bytes));

        /// <summary>Unsubscribes service events and cleans up any active JS contour-drawing session.</summary>
        public async ValueTask DisposeAsync()
        {
            L.LanguageChanged -= OnLanguageChanged;
            AnnotationStore.StoreChanged -= OnAnnotationStoreChanged;
            AnnotationStore.OpenStudyRequested -= OnOpenStudyRequestedAsync;
            await DisposeDrawSessionAsync();
            _dotNetRef?.Dispose();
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
