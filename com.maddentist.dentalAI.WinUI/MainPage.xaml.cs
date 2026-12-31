namespace com.maddentist.dentalAI.WinUI;

/// <summary>
/// Root MAUI <see cref="ContentPage"/> hosting the full-bleed <c>BlazorWebView</c> defined in <c>MainPage.xaml</c>.
/// </summary>
public partial class MainPage : ContentPage
{
    /// <summary>Initializes XAML layout and mounts the BlazorWebView component.</summary>
    public MainPage()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Exposes the underlying WinUI 3 <see cref="Microsoft.UI.Xaml.Controls.WebView2"/> instance
    /// hosting DentalAI's Blazor UI so native desktop services (such as direct A4 PDF export via
    /// <c>CoreWebView2.PrintToPdfAsync</c>) can operate without external PDF dependencies.
    /// </summary>
    public Microsoft.UI.Xaml.Controls.WebView2? NativeWebView =>
        blazorWebView.Handler?.PlatformView as Microsoft.UI.Xaml.Controls.WebView2;
}
