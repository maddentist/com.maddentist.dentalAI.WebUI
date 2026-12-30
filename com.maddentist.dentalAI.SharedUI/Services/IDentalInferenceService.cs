using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.AspNetCore.Components;

namespace com.maddentist.dentalAI.SharedUI.Services;

public interface IDentalInferenceService
{
    bool IsLoaded { get; }

    Task EnsureModelsLoadedAsync(Func<string, Task>? onProgress = null);

    Task<ImageDimensions?> LoadRadiographToCanvasAsync(ElementReference fileInput, ElementReference canvas);

    Task<ImageDimensions?> LoadRadiographBytesToCanvasAsync(byte[] bytes, string contentType, ElementReference canvas);

    Task<IReadOnlyList<ToothResult>> AnalyzeRadiographAsync(
        ElementReference canvas,
        Func<string, Task>? onProgress = null);
}
