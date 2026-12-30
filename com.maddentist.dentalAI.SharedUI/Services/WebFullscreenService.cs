using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class WebFullscreenService(IJSRuntime js) : IFullscreenService
{
    private DotNetObjectReference<WebFullscreenService>? _dotNetRef;
    private IJSObjectReference? _subscription;

    public bool IsFullscreen { get; private set; }

    public bool HasWindowControls => false;

    public event Action<bool>? FullscreenChanged;

    public void MinimizeWindow() { }

    public void CloseWindow() { }

    public void BeginWindowDrag() { }

    public async Task InitializeAsync()
    {
        if (_subscription is not null) return;

        try
        {
            IsFullscreen = await js.InvokeAsync<bool>("appInterop.isFullscreen");
            _dotNetRef = DotNetObjectReference.Create(this);
            _subscription = await js.InvokeAsync<IJSObjectReference>(
                "appInterop.registerFullscreenListener", _dotNetRef);
            FullscreenChanged?.Invoke(IsFullscreen);
        }
        catch (JSException ex)
        {
            Console.WriteLine($"Fullscreen listener setup failed: {ex.Message}");
        }
    }

    public async Task ToggleAsync()
    {
        try
        {
            IsFullscreen = await js.InvokeAsync<bool>("appInterop.toggleFullscreen");
            FullscreenChanged?.Invoke(IsFullscreen);
        }
        catch (JSException ex)
        {
            Console.WriteLine($"Fullscreen toggle failed: {ex.Message}");
        }
    }

    [JSInvokable]
    public void OnFullscreenChanged(bool isFullscreen)
    {
        if (IsFullscreen != isFullscreen)
        {
            IsFullscreen = isFullscreen;
            FullscreenChanged?.Invoke(isFullscreen);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_subscription is not null)
        {
            try
            {
                await _subscription.InvokeVoidAsync("dispose");
                await _subscription.DisposeAsync();
            }
            catch (JSException)
            {
                // Ignore if runtime is already shutting down
            }
        }

        _dotNetRef?.Dispose();
    }
}
