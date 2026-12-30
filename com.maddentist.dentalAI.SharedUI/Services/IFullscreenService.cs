namespace com.maddentist.dentalAI.SharedUI.Services;

public interface IFullscreenService : IAsyncDisposable
{
    bool IsFullscreen { get; }

    /// <summary>
    /// True on desktop hosts (WinUI 3) where the native title bar is removed
    /// and the Material 3 top bar provides drag, minimize, and close controls.
    /// </summary>
    bool HasWindowControls { get; }

    event Action<bool>? FullscreenChanged;

    Task InitializeAsync();

    Task ToggleAsync();

    void MinimizeWindow();

    void CloseWindow();

    void BeginWindowDrag();
}
