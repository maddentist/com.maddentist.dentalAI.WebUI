using com.maddentist.dentalAI.SharedUI.Services;
using com.maddentist.dentalAI.WinUI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureLifecycleEvents(events =>
            {
                events.AddWindows(windows =>
                {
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

        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton<IAppSettingsService, WinUIAppSettingsService>();
        builder.Services.AddSingleton<ILocalizationService, LocalizationService>();
        builder.Services.AddSingleton<IRadiographAnnotationStore, WinUIRadiographAnnotationStore>();
        builder.Services.AddScoped<IDentalInferenceService, DentalInferenceService>();
        builder.Services.AddSingleton<IFullscreenService, WinUIFullscreenService>();
        builder.Services.AddSingleton<IRadiographPickerService, WinUIRadiographPickerService>();
        builder.Services.AddSingleton<IRadiographBrowserService, WinUIRadiographBrowserService>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
