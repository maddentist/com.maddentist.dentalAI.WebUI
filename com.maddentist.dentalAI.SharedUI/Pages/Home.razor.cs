using System.Globalization;
using System.Security.Cryptography;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Pages
{
    public partial class Home
    {
        // Clinical panoramic FDI order (patient-facing): midline in center (11|21 over 41|31)
        private static readonly string[] Q1FdiOrder = ["18", "17", "16", "15", "14", "13", "12", "11"];
        private static readonly string[] Q2FdiOrder = ["21", "22", "23", "24", "25", "26", "27", "28"];
        private static readonly string[] Q4FdiOrder = ["48", "47", "46", "45", "44", "43", "42", "41"];
        private static readonly string[] Q3FdiOrder = ["31", "32", "33", "34", "35", "36", "37", "38"];

        private static readonly PathologyKind[] AllPathologies =
        [
            PathologyKind.Caries,
            PathologyKind.DeepCaries,
            PathologyKind.PeriapicalLesion,
            PathologyKind.Impacted
        ];

        [CascadingParameter(Name = "IsFullscreen")]
        public bool IsFullscreen { get; set; }

        private ElementReference _fileInput;
        private ElementReference _canvas;
        private ElementReference _drawSvg;
        private DotNetObjectReference<Home>? _dotNetRef;
        private IJSObjectReference? _drawSession;
        private bool _imageLoaded;
        private int _imageWidth;
        private int _imageHeight;
        private string? _currentImageHash;
        private string? _currentFileName;
        private string? _currentSourcePath;
        private bool _busy;
        private string? _busyMessage;
        private string? _errorMessage;
        private ToothFilter _filter = ToothFilter.All;
        private string? _selectedFdi;
        private bool _isEditMode;
        private bool _editorZoomEnabled = true;
        private bool _hideEditingOverlay;
        private bool _isDrawingContour;
        private string? _drawingTargetFdi;
        private string? _drawingZoomFdi;
        private int _draftPointCount;
        private bool _showContours = true;
        private bool _showBoxes = true;
        private bool _showLabels = true;
        private bool _browserOpen;
        private IReadOnlyList<ToothResult> _originalResults = [];
        private Dictionary<string, ToothResult> _originalResultsByFdi = [];
        private IReadOnlyList<ToothResult> _results = [];
        private Dictionary<string, ToothResult> _resultsByFdi = [];

        private bool _modelsLoaded => InferenceService.IsLoaded;
        private bool IsPageBusy => _busy || (!_modelsLoaded && string.IsNullOrEmpty(_errorMessage));
        private bool IsEditorActive => IsFullscreen && _isEditMode && _results.Count > 0;
        private bool HasAbsentTeeth => _results.Any(t => !t.IsPresent);
        private bool CanToggleEditingOverlay =>
            IsEditorActive
            && !_isDrawingContour
            && SelectedTooth is { IsPresent: true, HasGeometry: true };
        private bool CanZoomSelectedTooth =>
            IsEditorActive
            && _imageWidth > 0
            && _imageHeight > 0
            && GetZoomTargetBox() is not null;
        private bool IsZoomedOnTooth => CanZoomSelectedTooth && _editorZoomEnabled;
        private float CurrentZoomScale => GetZoomTargetBox() is { } box
            ? ComputeBoxZoomScale(box, _isDrawingContour)
            : 1f;
        private string RadiographMediaStyle => BuildRadiographMediaStyle();
        private int ModifiedCount => _results.Count(t => t.IsModified);
        private bool HasModifications => ModifiedCount > 0;

        private int PresentCount => _results.Count(t => t.IsPresent);
        private int SoundCount => _results.Count(t => t.IsPresent && t.IsSound);
        private int PathologyCount => _results.Count(t => t.IsPresent && !t.IsSound);
        private int AbsentCount => _results.Count(t => !t.IsPresent);

        private ToothResult? SelectedTooth =>
            _selectedFdi is not null && _resultsByFdi.TryGetValue(_selectedFdi, out var tooth)
                ? tooth
                : null;

        private float OverlayFontSize => MathF.Max(12f, MathF.Round(_imageWidth / 80f));
        private float OverlayStrokeWidth => MathF.Max(1.5f, MathF.Round(_imageWidth / 450f));

        private IEnumerable<ToothResult> OverlayTeeth => _results
            .Where(t => t.IsPresent && t.HasGeometry && MatchesFilter(t))
            // Draw sound teeth first, pathologies on top, and selected tooth last so its badge is unobstructed
            .OrderBy(t => t.Fdi == _selectedFdi ? 2 : (t.IsSound ? 0 : 1));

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

        private void OnLanguageChanged() => InvokeAsync(StateHasChanged);

        private void OnAnnotationStoreChanged() => _ = InvokeAsync(SyncCurrentRadiographFromStoreAsync);

        private Task OnOpenStudyRequestedAsync(string imageHash) =>
            InvokeAsync(() => OpenPendingStudyAsync(imageHash));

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

        private ToothResult? GetToothOrDefault(string fdi) =>
            _resultsByFdi.TryGetValue(fdi, out var tooth) ? tooth : null;

        private bool MatchesFilter(ToothResult tooth) => _filter switch
        {
            ToothFilter.Pathology => tooth.IsPresent && !tooth.IsSound,
            ToothFilter.Sound => tooth.IsPresent && tooth.IsSound,
            ToothFilter.Absent => !tooth.IsPresent,
            _ => true
        };

        private void SetFilter(ToothFilter filter) => _filter = filter;

        private void ToggleSelectTooth(string fdi)
        {
            _hideEditingOverlay = false;
            if (_isDrawingContour)
            {
                // Clicking a tooth in the arch while drawing switches the target tooth and smoothly pans/zooms to it
                _drawingTargetFdi = fdi;
                _drawingZoomFdi = fdi;
                _selectedFdi = fdi;
                _editorZoomEnabled = true;
                return;
            }
            _selectedFdi = _selectedFdi == fdi ? null : fdi;
        }

        private void ClearSelection()
        {
            _hideEditingOverlay = false;
            _selectedFdi = null;
        }

        private void ToggleHideEditingOverlay() => _hideEditingOverlay = !_hideEditingOverlay;

        private static string GetToothToneClass(ToothResult tooth)
        {
            if (!tooth.IsPresent) return "tone-absent";
            if (tooth.IsSound || tooth.Pathologies.Count == 0) return "tone-sound";
            return GetPathologyToneClass(tooth.Pathologies[0].Kind);
        }

        private static string GetPathologyToneClass(PathologyKind kind) => kind switch
        {
            PathologyKind.Caries => "tone-caries",
            PathologyKind.DeepCaries => "tone-deep-caries",
            PathologyKind.PeriapicalLesion => "tone-periapical",
            PathologyKind.Impacted => "tone-impacted",
            _ => "tone-deep-caries"
        };

        private static string F(float value) =>
            value.ToString("0.##", CultureInfo.InvariantCulture);

        private static string FormatPolygonPoints(List<Point2D> polygon) =>
            string.Join(" ", polygon.Select(p => $"{F(p.X)},{F(p.Y)}"));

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

        private static string GetToothTextColor(ToothResult tooth)
        {
            if (tooth.IsSound || tooth.Pathologies.Count == 0) return "#052E16";
            return tooth.Pathologies[0].Kind == PathologyKind.Caries ? "#451A03" : "#FFFFFF";
        }

        private static string GetToothLabel(ToothResult tooth) => tooth.Fdi;

        private static float EstimateBadgeWidth(string label, bool isModified, float fontSize) =>
            label.Length * fontSize * 0.60f
            + fontSize * 0.75f
            + (isModified ? fontSize * 0.55f : 0f);

        // Razor treats <text> as a directive tag, so render SVG <text> via RenderTreeBuilder.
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

        private async Task UpdateProgressAsync(string message)
        {
            _busyMessage = message;
            StateHasChanged();
            // Yield a frame so the browser paints the overlay/pill before heavy WASM/WebGPU work runs
            await Task.Delay(30);
        }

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

            if (_isDrawingContour && _drawSession is null && _imageWidth > 0 && _imageHeight > 0)
            {
                await AttachDrawSessionAsync();
            }
            else if (!_isDrawingContour && _drawSession is not null)
            {
                await DisposeDrawSessionAsync();
            }
        }

        private void OpenBrowserDialog() => _browserOpen = true;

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
                    // Ignore cleanup errors during navigation/shutdown
                }
            }
        }

        private async Task UndoDraftPointAsync()
        {
            if (_drawSession is null) return;
            try
            {
                await _drawSession.InvokeVoidAsync("undoPoint");
            }
            catch (JSException)
            {
                // Ignore interop errors
            }
        }

        private async Task FinishDraftContourAsync()
        {
            if (_drawSession is null) return;
            try
            {
                await _drawSession.InvokeAsync<bool>("finish");
            }
            catch (JSException)
            {
                // Ignore interop errors
            }
        }

        private async Task CancelContourDrawingAsync()
        {
            _isDrawingContour = false;
            _drawingTargetFdi = null;
            _drawingZoomFdi = null;
            _draftPointCount = 0;
            await DisposeDrawSessionAsync();
        }

        [JSInvokable]
        public void OnDraftPointCountChanged(int count)
        {
            if (_draftPointCount != count)
            {
                _draftPointCount = count;
                StateHasChanged();
            }
        }

        [JSInvokable]
        public async Task OnContourCancelled()
        {
            await CancelContourDrawingAsync();
            await InvokeAsync(StateHasChanged);
        }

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

            var polygon = rawPoints
                .Select(p => new Point2D(
                    Math.Clamp(p.X, 0f, _imageWidth),
                    Math.Clamp(p.Y, 0f, _imageHeight)))
                .ToList();

            float x1 = polygon.Min(p => p.X);
            float y1 = polygon.Min(p => p.Y);
            float x2 = polygon.Max(p => p.X);
            float y2 = polygon.Max(p => p.Y);

            if (x2 - x1 < 4f || y2 - y1 < 4f)
            {
                await InvokeAsync(StateHasChanged);
                return;
            }

            var resolvedFdi = !string.IsNullOrWhiteSpace(targetFdi) && _resultsByFdi.ContainsKey(targetFdi)
                ? targetFdi
                : SuggestBestAbsentFdi((x1 + x2) * 0.5f, (y1 + y2) * 0.5f);

            if (string.IsNullOrWhiteSpace(resolvedFdi) || !_resultsByFdi.TryGetValue(resolvedFdi, out var existing))
            {
                await InvokeAsync(StateHasChanged);
                return;
            }

            // Preserve existing pathologies if redrawing an already-present tooth; start Sound for newly added teeth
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

            _selectedFdi = resolvedFdi;
            _hideEditingOverlay = false;
            _editorZoomEnabled = true;
            await ApplyUpdatedToothAsync(updated);
            await InvokeAsync(StateHasChanged);
        }

        private string? SuggestBestAbsentFdi(float cx, float cy)
        {
            var absent = _results.Where(t => !t.IsPresent).Select(t => t.Fdi).ToHashSet();
            if (absent.Count == 0) return null;

            var presentWithGeom = _results.Where(t => t.IsPresent && t.HasGeometry).ToList();
            float midX = presentWithGeom.Count >= 4
                ? presentWithGeom.Average(t => (t.X1 + t.X2) * 0.5f)
                : _imageWidth * 0.5f;
            float midY = presentWithGeom.Count >= 4
                ? presentWithGeom.Average(t => (t.Y1 + t.Y2) * 0.5f)
                : _imageHeight * 0.5f;

            bool isRightSide = cx < midX; // Patient's right = viewer's left
            bool isUpper = cy < midY;

            // Ordered from midline (1) to wisdom tooth (8)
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
                // Typical teeth span ~5% to ~85% of half-width from midline
                float estimatedRank = 1f + Math.Clamp((normDist - 0.04f) / 0.78f, 0f, 1f) * 7f;
                return absentInQuadrant
                    .OrderBy(fdi => MathF.Abs((fdi[1] - '0') - estimatedRank))
                    .First();
            }

            return absent.OrderBy(f => f, StringComparer.Ordinal).First();
        }

        private void ToggleEditorZoom() => _editorZoomEnabled = !_editorZoomEnabled;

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

        private float ComputeBoxZoomScale((float X1, float Y1, float X2, float Y2) box, bool forDrawing)
        {
            if (_imageWidth <= 0 || _imageHeight <= 0) return 1f;
            float bw = MathF.Max(1f, box.X2 - box.X1) / _imageWidth;
            float bh = MathF.Max(1f, box.Y2 - box.Y1) / _imageHeight;

            if (forDrawing)
            {
                // Slightly wider framing when tracing so crown, root apex, and neighbors have breathing room
                float drawScaleH = 0.40f / MathF.Max(bh, 0.06f);
                float drawScaleW = 0.28f / MathF.Max(bw, 0.03f);
                return Math.Clamp(MathF.Min(drawScaleH, drawScaleW), 2.0f, 3.2f);
            }

            float scaleH = 0.50f / MathF.Max(bh, 0.06f);
            float scaleW = 0.35f / MathF.Max(bw, 0.03f);
            return Math.Clamp(MathF.Min(scaleH, scaleW), 2.2f, 4.0f);
        }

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
            // Bias slightly toward crown/label when inspecting; center evenly when tracing
            float ny = _isDrawingContour
                ? ((box.Y1 + box.Y2) * 0.5f) / _imageHeight
                : (box.Y1 * 0.54f + box.Y2 * 0.46f) / _imageHeight;

            float maxPan = (0.5f - (0.5f / scale)) * 100f;
            float tx = Math.Clamp((0.5f - nx) * 100f, -maxPan, maxPan);
            float ty = Math.Clamp((0.5f - ny) * 100f, -maxPan, maxPan);

            return $"{baseVars} transform: scale({F(scale)}) translate({F(tx)}%, {F(ty)}%);";
        }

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

            // 1. Interior arch gaps bounded on both sides (most likely missed detections)
            var interiorGap = absentList.FirstOrDefault(fdi => HasNeighbor(fdi, -1) && HasNeighbor(fdi, 1));
            if (interiorGap is not null) return interiorGap;

            // 2. Non-wisdom tooth adjacent to a detected tooth
            var adjacentNonWisdom = absentList.FirstOrDefault(fdi =>
                fdi[1] != '8' && (HasNeighbor(fdi, -1) || HasNeighbor(fdi, 1)));
            if (adjacentNonWisdom is not null) return adjacentNonWisdom;

            // 3. Any absent tooth adjacent to a detected tooth (e.g. wisdom tooth next to 7)
            var adjacentAny = absentList.FirstOrDefault(fdi => HasNeighbor(fdi, -1) || HasNeighbor(fdi, 1));
            if (adjacentAny is not null) return adjacentAny;

            return absentList[0];
        }

        private (float X1, float Y1, float X2, float Y2) EstimateAnatomicalToothBox(string fdi)
        {
            char q = fdi[0];
            int targetRank = fdi[1] - '0';
            bool isUpper = q is '1' or '2';
            bool isRightSide = q is '1' or '4'; // Patient's right = viewer's left
            float dir = isRightSide ? -1f : 1f;

            var allGeom = _results.Where(t => t.IsPresent && t.HasGeometry).ToList();
            float avgW = allGeom.Count > 0 ? allGeom.Average(t => t.X2 - t.X1) : _imageWidth * 0.048f;
            float avgH = allGeom.Count > 0 ? allGeom.Average(t => t.Y2 - t.Y1) : _imageHeight * 0.21f;

            // Estimate midline X and occlusal Y from detected teeth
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
                    // Exact linear interpolation between mesial and distal detected neighbors
                    float frac = (targetRank - mesial.Rank) / (float)(distal.Rank - mesial.Rank);
                    cx = mesial.Cx + (distal.Cx - mesial.Cx) * frac;
                    cy = mesial.Cy + (distal.Cy - mesial.Cy) * frac;
                    w = (mesial.W + distal.W) * 0.5f;
                    h = (mesial.H + distal.H) * 0.5f;
                }
                else
                {
                    // Extrapolate from nearest tooth in the quadrant using observed arch spacing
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
                // No teeth in this quadrant: check opposing arch or contralateral quadrant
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

            float halfW = MathF.Max(10f, w * 0.5f);
            float halfH = MathF.Max(10f, h * 0.5f);
            cx = Math.Clamp(cx, halfW, _imageWidth - halfW);
            cy = Math.Clamp(cy, halfH, _imageHeight - halfH);

            return (cx - halfW, cy - halfH, cx + halfW, cy + halfH);
        }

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

        private async Task ApplyUpdatedToothAsync(ToothResult updated)
        {
            var updatedList = _results
                .Select(t => t.Fdi == updated.Fdi ? updated : t)
                .ToList();

            _results = RecomputeModifiedFlags(updatedList);
            _resultsByFdi = _results.ToDictionary(t => t.Fdi);

            await PersistAnnotationsAsync();
        }

        private async Task RestoreSavedAnnotationsAsync(string? imageHash)
        {
            if (string.IsNullOrWhiteSpace(imageHash)) return;

            var saved = await AnnotationStore.GetAsync(imageHash);
            if (saved is null || saved.Results.Count == 0) return;

            _originalResults = saved.OriginalResults.Count > 0 ? saved.OriginalResults : saved.Results;
            _originalResultsByFdi = _originalResults.ToDictionary(t => t.Fdi);
            _results = RecomputeModifiedFlags(saved.Results);
            _resultsByFdi = _results.ToDictionary(t => t.Fdi);

            // Backfill SourcePath for records saved prior to direct reopen support
            if (string.IsNullOrWhiteSpace(saved.SourcePath) && !string.IsNullOrWhiteSpace(_currentSourcePath))
            {
                await AnnotationStore.SaveAsync(saved with { SourcePath = _currentSourcePath });
            }
        }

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

        private static bool IsToothModified(ToothResult current, ToothResult original)
        {
            if (current.IsPresent != original.IsPresent) return true;
            if (!current.IsPresent) return false;
            if (!SameGeometry(current, original)) return true;

            var currentKinds = current.Pathologies.Select(p => p.Kind).ToHashSet();
            var originalKinds = original.Pathologies.Select(p => p.Kind).ToHashSet();
            return !currentKinds.SetEquals(originalKinds);
        }

        private static bool SameGeometry(ToothResult a, ToothResult b) =>
            a.IsManualContour == b.IsManualContour
            && MathF.Abs(a.X1 - b.X1) < 0.5f
            && MathF.Abs(a.Y1 - b.Y1) < 0.5f
            && MathF.Abs(a.X2 - b.X2) < 0.5f
            && MathF.Abs(a.Y2 - b.Y2) < 0.5f
            && a.Polygon.Count == b.Polygon.Count;

        private static ToothResult CreateAbsentTooth(string fdi) => new(
            Fdi: fdi,
            Status: "Absent",
            IsPresent: false,
            IsSound: false,
            ToothScore: 0f,
            X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
            Polygon: [],
            Pathologies: []);

        private static string GetDefaultPathologyName(PathologyKind kind) => kind switch
        {
            PathologyKind.Impacted => "Impacted",
            PathologyKind.Caries => "Caries",
            PathologyKind.PeriapicalLesion => "Periapical Lesion",
            PathologyKind.DeepCaries => "Deep Caries",
            _ => kind.ToString()
        };

        private static string ComputeSha256Hex(byte[] bytes) =>
            Convert.ToHexStringLower(SHA256.HashData(bytes));

        public async ValueTask DisposeAsync()
        {
            L.LanguageChanged -= OnLanguageChanged;
            AnnotationStore.StoreChanged -= OnAnnotationStoreChanged;
            AnnotationStore.OpenStudyRequested -= OnOpenStudyRequestedAsync;
            await DisposeDrawSessionAsync();
            _dotNetRef?.Dispose();
        }

        private enum ToothFilter
        {
            All,
            Pathology,
            Sound,
            Absent
        }
    }
}
