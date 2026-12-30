using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.WebUI.Pages
{
    public partial class Home
    {
        private static readonly string[] FdiClasses =
        [
            "11","12","13","14","15","16","17","18",
            "21","22","23","24","25","26","27","28",
            "31","32","33","34","35","36","37","38",
            "41","42","43","44","45","46","47","48"
        ];

        private static readonly string[] DiseaseClasses =
            ["Impacted", "Caries", "Periapical Lesion", "Deep Caries"];

        private ElementReference _fileInput;
        private ElementReference _canvas;
        private bool _modelsLoaded;
        private bool _imageLoaded;
        private bool _busy;
        private string? _statusMessage = "Loading AI models...";
        private string? _errorMessage;
        private List<ToothResult> _results = [];

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                try
                {
                    await JS.InvokeAsync<bool>("yoloInterop.loadModel", "fdi", "models/teeth_fdi_seg.onnx");
                    await JS.InvokeAsync<bool>("yoloInterop.loadModel", "disease", "models/disease_seg.onnx");
                    _modelsLoaded = true;
                    _statusMessage = null;
                }
                catch (JSException ex)
                {
                    _errorMessage = $"Error loading models: {ex.Message}";
                    _statusMessage = null;
                    Console.WriteLine(_errorMessage);
                }
                StateHasChanged();
            }
        }

        private async Task OnFileSelected()
        {
            _results.Clear();
            _errorMessage = null;
            try
            {
                _imageLoaded = await JS.InvokeAsync<bool>("yoloInterop.drawFileToCanvas", _fileInput, _canvas);
            }
            catch (JSException ex)
            {
                _imageLoaded = false;
                _errorMessage = $"Error loading radiograph image: {ex.Message}";
                Console.WriteLine(_errorMessage);
            }
        }

        private async Task RunAnalysisAsync()
        {
            if (!_modelsLoaded || !_imageLoaded) return;

            _busy = true;
            _errorMessage = null;
            try
            {
                const int fdiInputSize = 640;
                const int diseaseInputSize = 1024; // Match the imgsz used during ONNX export

                // 1. Detect all teeth with FDI numbers + polygon contours
                var teeth = await JS.InvokeAsync<List<Detection>>(
                    "yoloInterop.detectAndSegmentFromCanvas",
                    "fdi", _canvas, fdiInputSize, FdiClasses.Length, 0.25f, 0.45f, 0.50f
                );

                // 2. Detect pathologies + lesion contours
                var diseases = await JS.InvokeAsync<List<Detection>>(
                    "yoloInterop.detectAndSegmentFromCanvas",
                    "disease", _canvas, diseaseInputSize, DiseaseClasses.Length, 0.25f, 0.45f, 0.50f
                );

                // 3. Merge in C# via IoU overlap
                _results = MergeTeethAndDiseases(teeth, diseases, minIoU: 0.25f);

                // 4. Render green (Sound) / red (Pathology) polygons + boxes + FDI labels
                await JS.InvokeVoidAsync("yoloInterop.drawToothResults", _canvas, _results);
            }
            catch (JSException ex)
            {
                _errorMessage = $"Error running analysis: {ex.Message}";
                Console.WriteLine(_errorMessage);
            }
            finally
            {
                _busy = false;
            }
        }

        private static List<ToothResult> MergeTeethAndDiseases(
            List<Detection> teeth,
            List<Detection> diseases,
            float minIoU)
        {
            // Keep only the single highest-confidence detection per FDI number
            var bestToothByFdi = teeth
                .Where(t => t.ClassId >= 0 && t.ClassId < FdiClasses.Length)
                .GroupBy(t => t.ClassId)
                .ToDictionary(g => FdiClasses[g.Key], g => g.OrderByDescending(t => t.Score).First());

            var merged = new List<ToothResult>(FdiClasses.Length);

            foreach (var fdi in FdiClasses)
            {
                if (!bestToothByFdi.TryGetValue(fdi, out var t))
                {
                    merged.Add(new ToothResult(
                        Fdi: fdi,
                        Status: "Absent",
                        IsPresent: false,
                        IsSound: false,
                        ToothScore: 0f,
                        X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
                        Polygon: []
                    ));
                    continue;
                }

                var matched = diseases
                    .Where(d => d.ClassId >= 0 && d.ClassId < DiseaseClasses.Length && ComputeIoU(t, d) >= minIoU)
                    .OrderByDescending(d => d.Score)
                    .Select(d => $"{DiseaseClasses[d.ClassId]} ({d.Score:P0})")
                    .ToList();

                bool isSound = matched.Count == 0;
                merged.Add(new ToothResult(
                    Fdi: fdi,
                    Status: isSound ? "Sound" : string.Join(", ", matched),
                    IsPresent: true,
                    IsSound: isSound,
                    ToothScore: t.Score,
                    X1: t.X1, Y1: t.Y1, X2: t.X2, Y2: t.Y2,
                    Polygon: t.Polygon
                ));
            }

            return merged; // Already ordered 11..18, 21..28, 31..38, 41..48
        }

        private static float ComputeIoU(Detection a, Detection b)
        {
            float ix1 = Math.Max(a.X1, b.X1);
            float iy1 = Math.Max(a.Y1, b.Y1);
            float ix2 = Math.Min(a.X2, b.X2);
            float iy2 = Math.Min(a.Y2, b.Y2);

            float inter = Math.Max(0, ix2 - ix1) * Math.Max(0, iy2 - iy1);
            float areaA = (a.X2 - a.X1) * (a.Y2 - a.Y1);
            float areaB = (b.X2 - b.X1) * (b.Y2 - b.Y1);
            float union = areaA + areaB - inter;
            return union > 0 ? inter / union : 0;
        }

        public sealed record Point2D(float X, float Y);

        public sealed record Detection(
            int ClassId,
            float Score,
            float X1,
            float Y1,
            float X2,
            float Y2,
            List<Point2D> Polygon
        );

        public sealed record ToothResult(
            string Fdi,
            string Status,
            bool IsPresent,
            bool IsSound,
            float ToothScore,
            float X1,
            float Y1,
            float X2,
            float Y2,
            List<Point2D> Polygon
        );
    }
}
