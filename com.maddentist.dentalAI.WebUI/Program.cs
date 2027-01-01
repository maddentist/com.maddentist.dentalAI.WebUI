using com.maddentist.dentalAI.SharedUI.Services;
using com.maddentist.dentalAI.WebUI;

using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

// ============================================================================
// Blazor WebAssembly Host Entry Point (com.maddentist.dentalAI.WebUI)
// Registers browser-backed implementations of all SharedUI service abstractions.
// ============================================================================

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Centralized offline-first diagnostic ring buffer & pluggable telemetry hook (zero network calls by default).
builder.Services.AddDentalTelemetry(builder.Logging, host: "webui");
DentalExceptionTelemetry.RegisterGlobalHandlers();

// Base HTTP client for fetching static assets (such as ONNX models in wwwroot/models/).
builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });

// Browser localStorage settings store + .resx runtime localization service + on-demand SPDX license & GitHub contributor fetchers.
builder.Services.AddScoped<IAppSettingsService, WebAppSettingsService>();
builder.Services.AddScoped<ILocalizationService, LocalizationService>();
builder.Services.AddScoped<ILicenseTextService, LicenseTextService>();
builder.Services.AddScoped<IGitHubContributorsService, GitHubContributorsService>();

// IndexedDB per-radiograph annotation & study image cache store.
builder.Services.AddScoped<IRadiographAnnotationStore, WebRadiographAnnotationStore>();

// Client-side ONNX Runtime Web dual-model inference coordinator.
builder.Services.AddScoped<IDentalInferenceService, DentalInferenceService>();

// Browser DOM Fullscreen API + File System Access API radiograph folder browser + Web Share/Clipboard export.
builder.Services.AddScoped<IFullscreenService, WebFullscreenService>();
builder.Services.AddScoped<IRadiographPickerService, WebRadiographPickerService>();
builder.Services.AddScoped<IRadiographBrowserService, WebRadiographBrowserService>();
builder.Services.AddScoped<IShareExportService, WebShareExportService>();
builder.Services.AddSingleton<IAppUpdateService, WebAppUpdateService>();
// WebAssembly-only 10s dismissible toast encouraging download of the 100% offline WinUI desktop app.
builder.Services.AddScoped<IOfflineAppToastService>(_ => new OfflineAppToastService(isWebHost: true));
// Non-dismissible 5s Buy Me a Coffee support toast shown after every completed AI inference.
builder.Services.AddScoped<ISupportToastService, SupportToastService>();
// Optional one-time privacy-preserving Buy Me a Coffee supporter verification service.
builder.Services.AddScoped<ISupporterVerificationService>(_ => new SupporterVerificationService());
// Opt-in annotation review submission service (only calls the network when explicit consent is confirmed).
builder.Services.AddScoped<IAnnotationReviewSubmissionService>(_ => new AnnotationReviewSubmissionService());
builder.Services.AddScoped<IReviewSubmissionPromptService, ReviewSubmissionPromptService>();
builder.Services.AddScoped<IPendingExitGuardService, PendingExitGuardService>();

await builder.Build().RunAsync();
