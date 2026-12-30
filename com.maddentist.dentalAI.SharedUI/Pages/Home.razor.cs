using System.Globalization;
using System.Security.Cryptography;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;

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
        private bool _imageLoaded;
        private int _imageWidth;
        private int _imageHeight;
        private string? _currentImageHash;
        private string? _currentFileName;
        private bool _busy;
        private string? _busyMessage;
        private string? _errorMessage;
        private ToothFilter _filter = ToothFilter.All;
        private string? _selectedFdi;
        private bool _isEditMode;
        private bool _editorZoomEnabled = true;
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
        private bool CanZoomSelectedTooth =>
            IsEditorActive
            && _imageWidth > 0
            && _imageHeight > 0
            && SelectedTooth is { IsPresent: true, HasGeometry: true };
        private bool IsZoomedOnTooth => CanZoomSelectedTooth && _editorZoomEnabled;
        private float CurrentZoomScale => SelectedTooth is { IsPresent: true, HasGeometry: true } tooth
            ? ComputeToothZoomScale(tooth)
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
        }

        protected override void OnParametersSet()
        {
            if (!IsFullscreen && _isEditMode)
            {
                _isEditMode = false;
            }
        }

        private void OnLanguageChanged() => InvokeAsync(StateHasChanged);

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

        private void ToggleSelectTooth(string fdi) =>
            _selectedFdi = _selectedFdi == fdi ? null : fdi;

        private void ClearSelection() => _selectedFdi = null;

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
                    return;
                }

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

        private void OpenBrowserDialog() => _browserOpen = true;

        private async Task OnBrowserImageSelectedAsync(PickedRadiograph picked)
        {
            ResetChartState();
            _errorMessage = null;
            _currentImageHash = ComputeSha256Hex(picked.Bytes);
            _currentFileName = picked.FileName;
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

        private void ToggleEditMode()
        {
            if (!IsFullscreen || _results.Count == 0) return;
            _isEditMode = !_isEditMode;
            if (_isEditMode)
            {
                _editorZoomEnabled = true;
            }
        }

        private void ToggleEditorZoom() => _editorZoomEnabled = !_editorZoomEnabled;

        private float ComputeToothZoomScale(ToothResult tooth)
        {
            if (_imageWidth <= 0 || _imageHeight <= 0 || !tooth.HasGeometry) return 1f;
            float bw = (tooth.X2 - tooth.X1) / _imageWidth;
            float bh = (tooth.Y2 - tooth.Y1) / _imageHeight;
            float scaleH = 0.50f / MathF.Max(bh, 0.06f);
            float scaleW = 0.35f / MathF.Max(bw, 0.03f);
            return Math.Clamp(MathF.Min(scaleH, scaleW), 2.2f, 4.0f);
        }

        private string BuildRadiographMediaStyle()
        {
            if (_imageWidth <= 0 || _imageHeight <= 0) return string.Empty;

            var baseVars = $"--img-w: {_imageWidth}; --img-h: {_imageHeight};";
            if (!IsZoomedOnTooth || SelectedTooth is not { IsPresent: true, HasGeometry: true } tooth)
            {
                return baseVars;
            }

            float scale = ComputeToothZoomScale(tooth);
            float nx = ((tooth.X1 + tooth.X2) * 0.5f) / _imageWidth;
            // Bias slightly toward crown/label so the FDI badge stays comfortably framed
            float ny = (tooth.Y1 * 0.54f + tooth.Y2 * 0.46f) / _imageHeight;

            float maxPan = (0.5f - (0.5f / scale)) * 100f;
            float tx = Math.Clamp((0.5f - nx) * 100f, -maxPan, maxPan);
            float ty = Math.Clamp((0.5f - ny) * 100f, -maxPan, maxPan);

            return $"{baseVars} transform: scale({F(scale)}) translate({F(tx)}%, {F(ty)}%);";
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
                    Results: _results);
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
            MathF.Abs(a.X1 - b.X1) < 0.5f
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

        public void Dispose() => L.LanguageChanged -= OnLanguageChanged;

        private enum ToothFilter
        {
            All,
            Pathology,
            Sound,
            Absent
        }
    }
}
