using System.Runtime.InteropServices;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Manages native WinUI 3 window presentation: frameless title-bar removal, true OS-level
/// <see cref="AppWindowPresenterKind.FullScreen"/> mode (which persists across file pickers),
/// Win32 caption-drag forwarding, minimize, and close (with pending-reviews exit guard).
/// </summary>
public sealed class WinUIFullscreenService(IPendingExitGuardService exitGuard) : IFullscreenService
{
    /// <summary>Win32 message sent to initiate a non-client left-button press (used to trigger OS window drag).</summary>
    private const uint WM_NCLBUTTONDOWN = 0x00A1;

    /// <summary>Win32 hit-test code representing the window title-bar caption area.</summary>
    private const nint HTCAPTION = 2;

    /// <summary>Cached WinUI 3 <see cref="AppWindow"/> handle for presenter and title-bar manipulation.</summary>
    private AppWindow? _appWindow;

    /// <summary>Cached native WinUI 3 XAML <see cref="Microsoft.UI.Xaml.Window"/> instance.</summary>
    private Microsoft.UI.Xaml.Window? _nativeWindow;

    /// <summary>Underlying Win32 HWND used for <see cref="SendMessage"/> drag initiation.</summary>
    private nint _hwnd;

    /// <inheritdoc />
    public bool IsFullscreen { get; private set; }

    /// <inheritdoc />
    /// <remarks>WinUI strips the native OS title bar, so the Material 3 top bar renders minimize/close/drag chrome.</remarks>
    public bool HasWindowControls => true;

    /// <inheritdoc />
    public event Action<bool>? FullscreenChanged;

    /// <inheritdoc />
    public Task InitializeAsync() =>
        MainThread.InvokeOnMainThreadAsync(() =>
        {
            var appWindow = EnsureAppWindow();
            if (appWindow is null) return;

            ApplyTitleBarRemoval(appWindow, _nativeWindow);
            UpdateState(appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen);
        });

    /// <inheritdoc />
    public Task ToggleAsync() =>
        MainThread.InvokeOnMainThreadAsync(() =>
        {
            var appWindow = EnsureAppWindow();
            if (appWindow is null) return;

            var target = appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
                ? AppWindowPresenterKind.Overlapped
                : AppWindowPresenterKind.FullScreen;

            appWindow.SetPresenter(target);

            // Re-apply frameless border styling whenever returning from FullScreen to Overlapped presenter.
            if (target == AppWindowPresenterKind.Overlapped)
            {
                ApplyTitleBarRemoval(appWindow, _nativeWindow);
            }

            UpdateState(appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen);
        });

    /// <inheritdoc />
    public void MinimizeWindow()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var appWindow = EnsureAppWindow();
            if (appWindow is null) return;

            // Only OverlappedPresenter supports Minimize(); drop out of FullScreen first if needed.
            if (appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                ApplyTitleBarRemoval(appWindow, _nativeWindow);
            }

            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Minimize();
            }
        });
    }

    /// <inheritdoc />
    public void CloseWindow()
    {
        // Intercept explicit UI close button clicks directly because Window.Close() may bypass AppWindow.Closing.
        if (exitGuard.ShouldInterceptClose())
        {
            exitGuard.RequestExitPrompt();
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            EnsureAppWindow();
            _nativeWindow?.Close();
        });
    }

    /// <inheritdoc />
    public void BeginWindowDrag()
    {
        if (IsFullscreen) return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            EnsureAppWindow();
            if (_hwnd != nint.Zero && !IsFullscreen)
            {
                // Release WebView2's mouse capture and hand off to Windows' native caption-drag loop.
                ReleaseCapture();
                SendMessage(_hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        });
    }

    /// <summary>
    /// Collapses the native Windows title bar while keeping crisp window resize borders.
    /// Called both on initial window creation (<c>MauiProgram</c>) and whenever returning to windowed mode.
    /// </summary>
    /// <param name="appWindow">Target WinUI 3 <see cref="AppWindow"/>.</param>
    /// <param name="nativeWindow">Optional WinUI XAML window to extend content into the title bar.</param>
    public static void ApplyTitleBarRemoval(AppWindow appWindow, Microsoft.UI.Xaml.Window? nativeWindow = null)
    {
        if (nativeWindow is not null)
        {
            nativeWindow.ExtendsContentIntoTitleBar = true;
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
            appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        }

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }
    }

    /// <summary>
    /// Lazily resolves and caches the WinUI 3 <see cref="AppWindow"/>, XAML window, and HWND
    /// from the active MAUI window, subscribing to <see cref="AppWindow.Changed"/> once.
    /// </summary>
    private AppWindow? EnsureAppWindow()
    {
        if (_appWindow is not null) return _appWindow;

        var windows = Application.Current?.Windows;
        var mauiWindow = windows is { Count: > 0 } ? windows[0] : null;
        if (mauiWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
        {
            return null;
        }

        _nativeWindow = nativeWindow;
        _hwnd = WindowNative.GetWindowHandle(nativeWindow);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        if (_appWindow is not null)
        {
            _appWindow.Changed += OnAppWindowChanged;
            _appWindow.Closing += OnAppWindowClosing;
        }

        return _appWindow;
    }

    /// <summary>Cancels window closing when unsent pending reviews exist and asks the UI to warn the user.</summary>
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (exitGuard.ShouldInterceptClose())
        {
            args.Cancel = true;
            exitGuard.RequestExitPrompt();
        }
    }

    /// <summary>Reacts to OS-level presenter transitions (e.g., Win+Shift+Enter or monitor changes).</summary>
    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange)
        {
            if (sender.Presenter.Kind == AppWindowPresenterKind.Overlapped)
            {
                ApplyTitleBarRemoval(sender, _nativeWindow);
            }
            UpdateState(sender.Presenter.Kind == AppWindowPresenterKind.FullScreen);
        }
    }

    /// <summary>Updates <see cref="IsFullscreen"/> and notifies subscribed Blazor components if changed.</summary>
    private void UpdateState(bool isFullscreen)
    {
        if (IsFullscreen != isFullscreen)
        {
            IsFullscreen = isFullscreen;
            FullscreenChanged?.Invoke(isFullscreen);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_appWindow is not null)
        {
            _appWindow.Changed -= OnAppWindowChanged;
            _appWindow.Closing -= OnAppWindowClosing;
            _appWindow = null;
        }
        _nativeWindow = null;
        _hwnd = nint.Zero;
        return ValueTask.CompletedTask;
    }

    /// <summary>Win32 P/Invoke releasing current window mouse capture prior to starting an OS window drag.</summary>
    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    /// <summary>Win32 P/Invoke forwarding a caption-drag message directly to the native window procedure.</summary>
    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);
}
