using System.Globalization;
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

        [CascadingParameter(Name = "IsFullscreen")]
        public bool IsFullscreen { get; set; }

        private ElementReference _fileInput;
        private ElementReference _canvas;
        private bool _imageLoaded;
        private int _imageWidth;
        private int _imageHeight;
        private bool _busy;
        private string? _busyMessage;
        private string? _errorMessage;
        private ToothFilter _filter = ToothFilter.All;
        private string? _selectedFdi;
        private bool _showContours = true;
        private bool _showBoxes = true;
        private bool _showLabels = true;
        private bool _browserOpen;
        private IReadOnlyList<ToothResult> _results = [];
        private Dictionary<string, ToothResult> _resultsByFdi = [];

        private bool _modelsLoaded => InferenceService.IsLoaded;
        private bool IsPageBusy => _busy || (!_modelsLoaded && string.IsNullOrEmpty(_errorMessage));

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
            .Where(t => t.IsPresent && MatchesFilter(t))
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

        private float EstimateBadgeWidth(string label) =>
            label.Length * OverlayFontSize * 0.60f + OverlayFontSize * 0.75f;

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
            _errorMessage = null;
            _results = [];
            _resultsByFdi = [];
            _filter = ToothFilter.All;
            _selectedFdi = null;
            _busy = true;
            try
            {
                await UpdateProgressAsync(L.Format("Progress_LoadingFile", picked.FileName));
                var dims = await InferenceService.LoadRadiographBytesToCanvasAsync(
                    picked.Bytes, picked.ContentType, _canvas);
                ApplyLoadedDimensions(dims);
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
            _results = [];
            _resultsByFdi = [];
            _filter = ToothFilter.All;
            _selectedFdi = null;
            _errorMessage = null;
            _busy = true;
            try
            {
                await UpdateProgressAsync(L["Progress_LoadingRadiograph"]);
                var dims = await InferenceService.LoadRadiographToCanvasAsync(_fileInput, _canvas);
                ApplyLoadedDimensions(dims);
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
            _selectedFdi = null;
            _errorMessage = null;
            try
            {
                _results = await InferenceService.AnalyzeRadiographAsync(_canvas, UpdateProgressAsync);
                _resultsByFdi = _results.ToDictionary(t => t.Fdi);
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
