namespace com.maddentist.dentalAI.WinUI;

/// <summary>
/// MAUI Application entry class responsible for creating the frameless main desktop window.
/// </summary>
public partial class App : Application
{
    /// <summary>Initializes XAML application resources.</summary>
    public App()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Creates the primary window hosting <see cref="MainPage"/> and explicitly hides the default
    /// MAUI <see cref="TitleBar"/> so no white native title-bar strip appears above the Material 3 top bar.
    /// </summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new MainPage())
        {
            Title = "DentalAI",
            TitleBar = new TitleBar
            {
                IsVisible = false
            }
        };
    }
}
