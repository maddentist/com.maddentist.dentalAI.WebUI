using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Blazor WebAssembly implementation of <see cref="IFullscreenService"/> backed by the browser's
/// DOM Fullscreen API (<c>document.documentElement.requestFullscreen</c>) via <c>appInterop.js</c>.
/// </summary>
/// <param name="js">Blazor JavaScript runtime used to invoke fullscreen interop helpers.</param>
/// <param name="logger">Optional structured logger for fullscreen interop diagnostics.</param>
public sealed class WebFullscreenService(IJSRuntime js, ILogger<WebFullscreenService>? logger = null) : IFullscreenService
{
    private readonly ILogger<WebFullscreenService> _logger = logger ?? NullLogger<WebFullscreenService>.Instance;
    /// <summary>Managed callback handle passed to JS so browser fullscreenchange events notify .NET.</summary>
    private DotNetObjectReference<WebFullscreenService>? _dotNetRef;

    /// <summary>Disposable JS listener handle returned by <c>appInterop.registerFullscreenListener</c>.</summary>
    private IJSObjectReference? _subscription;

    /// <inheritdoc />
    public bool IsFullscreen { get; private set; }

    /// <inheritdoc />
    /// <remarks>WebAssembly runs inside a browser tab and never renders custom desktop window chrome.</remarks>
    public bool HasWindowControls => false;

    /// <inheritdoc />
    public event Action<bool>? FullscreenChanged;

    /// <inheritdoc />
    public void MinimizeWindow() { }

    /// <inheritdoc />
    public void CloseWindow() { }

    /// <inheritdoc />
    public void BeginWindowDrag() { }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        // Idempotent guard: only register the DOM event listeners once per service lifetime.
        if (_subscription is not null) return;

        try
        {
            // Query initial state and subscribe to fullscreenchange + file-picker auto-restore hooks.
            IsFullscreen = await js.InvokeAsync<bool>("appInterop.isFullscreen");
            _dotNetRef = DotNetObjectReference.Create(this);
            _subscription = await js.InvokeAsync<IJSObjectReference>(
                "appInterop.registerFullscreenListener", _dotNetRef);
            FullscreenChanged?.Invoke(IsFullscreen);
        }
        catch (JSException ex)
        {
            DentalLogMessages.FullscreenListenerSetupFailed(_logger, ex);
        }
    }

    /// <inheritdoc />
    public async Task ToggleAsync()
    {
        try
        {
            IsFullscreen = await js.InvokeAsync<bool>("appInterop.toggleFullscreen");
            FullscreenChanged?.Invoke(IsFullscreen);
        }
        catch (JSException ex)
        {
            DentalLogMessages.FullscreenToggleFailed(_logger, ex);
        }
    }

    /// <summary>
    /// Callback invoked from <c>appInterop.js</c> whenever the browser enters or exits fullscreen
    /// (e.g., when the user presses Escape).
    /// </summary>
    /// <param name="isFullscreen">True if the document currently has an active fullscreen element.</param>
    [JSInvokable]
    public void OnFullscreenChanged(bool isFullscreen)
    {
        if (IsFullscreen != isFullscreen)
        {
            IsFullscreen = isFullscreen;
            FullscreenChanged?.Invoke(isFullscreen);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_subscription is not null)
        {
            try
            {
                // Detach all DOM listeners registered in appInterop.js before releasing the JS handle.
                await _subscription.InvokeVoidAsync("dispose");
                await _subscription.DisposeAsync();
            }
            catch (JSException)
            {
                // Ignore if runtime is already shutting down.
            }
        }

        _dotNetRef?.Dispose();
    }
}
