using com.maddentist.dentalAI.SharedUI.Services;
using com.maddentist.dentalAI.WinUI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI;

/// <summary>
/// .NET MAUI / WinUI 3 Blazor Hybrid host bootstrapper.
/// Removes the native Windows title bar on window creation so the shared Material 3 top bar
/// acts as custom frameless chrome, and registers native Windows implementations of all SharedUI services.
/// </summary>
public static class MauiProgram
{
    /// <summary>
    /// Configures the MAUI application host, native Windows lifecycle hooks, BlazorWebView, and DI services.
    /// </summary>
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureLifecycleEvents(events =>
            {
                events.AddWindows(windows =>
                {
                    // Strip the default OS title bar as soon as the native WinUI 3 window handle is created.
                    windows.OnWindowCreated(window =>
                    {
                        var hwnd = WindowNative.GetWindowHandle(window);
                        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
                        var appWindow = AppWindow.GetFromWindowId(windowId);
                        if (appWindow is not null)
                        {
                            WinUIFullscreenService.ApplyTitleBarRemoval(appWindow, window);
                        }
                    });
                });
            });

        // Register BlazorWebView hosting SharedUI Razor components inside WebView2.
        builder.Services.AddMauiBlazorWebView();

        // Native Windows preferences + .resx localization + local AppDataDirectory annotation store + license & contributor fetchers.
        builder.Services.AddSingleton<IAppSettingsService, WinUIAppSettingsService>();
        builder.Services.AddSingleton<ILocalizationService, LocalizationService>();
        builder.Services.AddSingleton<IRadiographAnnotationStore, WinUIRadiographAnnotationStore>();
        builder.Services.AddSingleton<ILicenseTextService>(_ => new LicenseTextService());
        builder.Services.AddSingleton<IGitHubContributorsService>(_ => new GitHubContributorsService());

        // ONNX Runtime Web inference service running inside the embedded WebView2 runtime.
        builder.Services.AddScoped<IDentalInferenceService, DentalInferenceService>();

        // Native AppWindow fullscreen/chrome, FileOpenPicker fallback, System.IO radiograph browser, and Windows Share/Save export.
        builder.Services.AddSingleton<IFullscreenService, WinUIFullscreenService>();
        builder.Services.AddSingleton<IRadiographPickerService, WinUIRadiographPickerService>();
        builder.Services.AddSingleton<IRadiographBrowserService, WinUIRadiographBrowserService>();
        builder.Services.AddSingleton<IShareExportService, WinUIShareExportService>();
        builder.Services.AddSingleton<IAppUpdateService, WinUIAppUpdateService>();
        // Disabled on WinUI desktop because the user is already running the 100% offline native app.
        builder.Services.AddSingleton<IOfflineAppToastService>(_ => new OfflineAppToastService(isWebHost: false));
        // Non-dismissible 5s Buy Me a Coffee support toast shown after every completed AI inference.
        builder.Services.AddSingleton<ISupportToastService, SupportToastService>();
        // Optional one-time privacy-preserving Buy Me a Coffee supporter verification service.
        builder.Services.AddSingleton<ISupporterVerificationService>(_ => new SupporterVerificationService());
        // Opt-in annotation review submission service (only calls the network when explicit consent is confirmed).
        builder.Services.AddSingleton<IAnnotationReviewSubmissionService>(_ => new AnnotationReviewSubmissionService());
        builder.Services.AddSingleton<IReviewSubmissionPromptService, ReviewSubmissionPromptService>();
        builder.Services.AddSingleton<IPendingExitGuardService, PendingExitGuardService>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        // Centralized offline-first diagnostic ring buffer & pluggable telemetry hook (zero network calls by default).
        // In Debug builds, AddDebug() above forwards all ILogger messages straight to Visual Studio's Output window.
        builder.Services.AddDentalTelemetry(builder.Logging, host: "winui");
        DentalExceptionTelemetry.RegisterGlobalHandlers();

        return builder.Build();
    }
}
