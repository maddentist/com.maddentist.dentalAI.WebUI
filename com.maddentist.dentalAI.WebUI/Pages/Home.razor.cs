using System.Globalization;
using com.maddentist.dentalAI.WebUI.Models;
using Microsoft.AspNetCore.Components;

namespace com.maddentist.dentalAI.WebUI.Pages
{
    public partial class Home
    {
        private ElementReference _fileInput;
        private ElementReference _canvas;
        private bool _imageLoaded;
        private int _imageWidth;
        private int _imageHeight;
        private bool _busy;
        private string? _busyMessage = "Loading AI models...";
        private string? _errorMessage;
        private ToothFilter _filter = ToothFilter.All;
        private string? _selectedFdi;
        private bool _showContours = true;
        private bool _showBoxes = true;
        private bool _showLabels = true;
        private IReadOnlyList<ToothResult> _results = [];

        private bool _modelsLoaded => InferenceService.IsLoaded;
        private bool IsPageBusy => _busy || (!_modelsLoaded && string.IsNullOrEmpty(_errorMessage));

        private int PresentCount => _results.Count(t => t.IsPresent);
        private int SoundCount => _results.Count(t => t.IsPresent && t.IsSound);
        private int PathologyCount => _results.Count(t => t.IsPresent && !t.IsSound);
        private int AbsentCount => _results.Count(t => !t.IsPresent);

        private float OverlayFontSize => MathF.Max(12f, MathF.Round(_imageWidth / 80f));
        private float OverlayStrokeWidth => MathF.Max(1.5f, MathF.Round(_imageWidth / 450f));

        private IEnumerable<ToothResult> FilteredResults => _filter switch
        {
            ToothFilter.Pathology => _results.Where(t => t.IsPresent && !t.IsSound),
            ToothFilter.Sound => _results.Where(t => t.IsPresent && t.IsSound),
            ToothFilter.Absent => _results.Where(t => !t.IsPresent),
            _ => _results
        };

        private IEnumerable<ToothResult> OverlayTeeth => FilteredResults
            .Where(t => t.IsPresent)
            // Draw sound teeth first, pathologies on top, and selected tooth last so its badge is unobstructed
            .OrderBy(t => t.Fdi == _selectedFdi ? 2 : (t.IsSound ? 0 : 1));

        private void SetFilter(ToothFilter filter) => _filter = filter;

        private void ToggleSelectTooth(string fdi) =>
            _selectedFdi = _selectedFdi == fdi ? null : fdi;

        private static string F(float value) =>
            value.ToString("0.##", CultureInfo.InvariantCulture);

        private static string FormatPolygonPoints(List<Point2D> polygon) =>
            string.Join(" ", polygon.Select(p => $"{F(p.X)},{F(p.Y)}"));

        private static string GetToothColor(ToothResult tooth) =>
            tooth.IsSound ? "#22C55E" : "#FF3B30";

        private static string GetToothTextColor(ToothResult tooth) =>
            tooth.IsSound ? "#052E16" : "#FFFFFF";

        private static string GetToothLabel(ToothResult tooth) =>
            tooth.IsSound ? tooth.Fdi : $"{tooth.Fdi}: {tooth.Status}";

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

        private async Task OnFileSelected()
        {
            _results = [];
            _filter = ToothFilter.All;
            _selectedFdi = null;
            _errorMessage = null;
            _busy = true;
            try
            {
                await UpdateProgressAsync("Loading radiograph...");
                var dims = await InferenceService.LoadRadiographToCanvasAsync(_fileInput, _canvas);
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
            catch (Exception ex)
            {
                _imageLoaded = false;
                _imageWidth = 0;
                _imageHeight = 0;
                _errorMessage = ex.Message;
                Console.WriteLine(_errorMessage);
            }
            finally
            {
                _busy = false;
                _busyMessage = null;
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

        private enum ToothFilter
        {
            All,
            Pathology,
            Sound,
            Absent
        }
    }
}
