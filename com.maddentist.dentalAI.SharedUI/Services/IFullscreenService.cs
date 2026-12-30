namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Abstracts fullscreen presentation and desktop window chrome controls across WebAssembly
/// (Browser Fullscreen API) and WinUI 3 (native <c>AppWindow</c> frameless presentation).
/// </summary>
public interface IFullscreenService : IAsyncDisposable
{
    /// <summary>
    /// True when the application is currently displayed in fullscreen mode.
    /// </summary>
    bool IsFullscreen { get; }

    /// <summary>
    /// True on desktop hosts (WinUI 3) where the native OS title bar is removed
    /// and the Material 3 top bar provides drag, minimize, and close controls.
    /// </summary>
    bool HasWindowControls { get; }

    /// <summary>
    /// Raised whenever fullscreen state changes (via UI toggle, Escape key, or OS presenter change).
    /// </summary>
    event Action<bool>? FullscreenChanged;

    /// <summary>
    /// Initializes host fullscreen listeners and synchronizes <see cref="IsFullscreen"/> with the current window state.
    /// </summary>
    Task InitializeAsync();

    /// <summary>
    /// Toggles between normal windowed mode and fullscreen mode.
    /// </summary>
    Task ToggleAsync();

    /// <summary>
    /// Minimizes the desktop window (no-op on WebAssembly).
    /// </summary>
    void MinimizeWindow();

    /// <summary>
    /// Closes the desktop window (no-op on WebAssembly).
    /// </summary>
    void CloseWindow();

    /// <summary>
    /// Initiates a native OS window drag when the user drags the custom Material 3 top bar
    /// in windowed mode on desktop hosts (no-op on WebAssembly or while fullscreen).
    /// </summary>
    void BeginWindowDrag();
}
