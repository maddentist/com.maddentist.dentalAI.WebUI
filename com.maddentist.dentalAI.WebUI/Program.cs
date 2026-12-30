using com.maddentist.dentalAI.SharedUI.Services;
using com.maddentist.dentalAI.WebUI;

using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<IAppSettingsService, WebAppSettingsService>();
builder.Services.AddScoped<ILocalizationService, LocalizationService>();
builder.Services.AddScoped<IRadiographAnnotationStore, WebRadiographAnnotationStore>();
builder.Services.AddScoped<IDentalInferenceService, DentalInferenceService>();
builder.Services.AddScoped<IFullscreenService, WebFullscreenService>();
builder.Services.AddScoped<IRadiographPickerService, WebRadiographPickerService>();
builder.Services.AddScoped<IRadiographBrowserService, WebRadiographBrowserService>();

await builder.Build().RunAsync();
