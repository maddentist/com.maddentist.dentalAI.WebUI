using System.Runtime.InteropServices;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Manages native WinUI 3 window presentation: borderless title-bar removal,
/// true OS-level fullscreen (persisting across file pickers), drag, minimize, and close.
/// </summary>
public sealed class WinUIFullscreenService : IFullscreenService
{
    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const nint HTCAPTION = 2;

    private AppWindow? _appWindow;
    private Microsoft.UI.Xaml.Window? _nativeWindow;
    private nint _hwnd;

    public bool IsFullscreen { get; private set; }

    public bool HasWindowControls => true;

    public event Action<bool>? FullscreenChanged;

    public Task InitializeAsync() =>
        MainThread.InvokeOnMainThreadAsync(() =>
        {
            var appWindow = EnsureAppWindow();
            if (appWindow is null) return;

            ApplyTitleBarRemoval(appWindow, _nativeWindow);
            UpdateState(appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen);
        });

    public Task ToggleAsync() =>
        MainThread.InvokeOnMainThreadAsync(() =>
        {
            var appWindow = EnsureAppWindow();
            if (appWindow is null) return;

            var target = appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
                ? AppWindowPresenterKind.Overlapped
                : AppWindowPresenterKind.FullScreen;

            appWindow.SetPresenter(target);
            if (target == AppWindowPresenterKind.Overlapped)
            {
                ApplyTitleBarRemoval(appWindow, _nativeWindow);
            }

            UpdateState(appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen);
        });

    public void MinimizeWindow()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var appWindow = EnsureAppWindow();
            if (appWindow is null) return;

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

    public void CloseWindow()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            EnsureAppWindow();
            _nativeWindow?.Close();
        });
    }

    public void BeginWindowDrag()
    {
        if (IsFullscreen) return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            EnsureAppWindow();
            if (_hwnd != nint.Zero && !IsFullscreen)
            {
                ReleaseCapture();
                SendMessage(_hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        });
    }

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

    private AppWindow? EnsureAppWindow()
    {
        if (_appWindow is not null) return _appWindow;

        var mauiWindow = Application.Current?.Windows.FirstOrDefault();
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
        }

        return _appWindow;
    }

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

    private void UpdateState(bool isFullscreen)
    {
        if (IsFullscreen != isFullscreen)
        {
            IsFullscreen = isFullscreen;
            FullscreenChanged?.Invoke(isFullscreen);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_appWindow is not null)
        {
            _appWindow.Changed -= OnAppWindowChanged;
            _appWindow = null;
        }
        _nativeWindow = null;
        _hwnd = nint.Zero;
        return ValueTask.CompletedTask;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);
}
