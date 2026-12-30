using com.maddentist.dentalAI.WebUI.Models;
using Microsoft.AspNetCore.Components;

namespace com.maddentist.dentalAI.WebUI.Services;

public interface IDentalInferenceService
{
    bool IsLoaded { get; }

    Task EnsureModelsLoadedAsync(Func<string, Task>? onProgress = null);

    Task<ImageDimensions?> LoadRadiographToCanvasAsync(ElementReference fileInput, ElementReference canvas);

    Task<IReadOnlyList<ToothResult>> AnalyzeRadiographAsync(
        ElementReference canvas,
        Func<string, Task>? onProgress = null);
}
