namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Coordinates the WebAssembly-only dismissible toast notification encouraging users to download
/// the 100% offline WinUI 3 desktop installer from the latest GitHub Release.
/// </summary>
public interface IOfflineAppToastService : IDisposable
{
    /// <summary>
    /// <c>true</c> on the Blazor WebAssembly host where the offline desktop download toast is enabled;
    /// <c>false</c> on the WinUI 3 desktop host where the user is already running the offline app.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary><c>true</c> while the toast is currently visible on screen.</summary>
    bool IsVisible { get; }

    /// <summary>
    /// Monotonic counter incremented each time <see cref="Show"/> activates or restarts the toast,
    /// allowing the UI to cleanly reset its CSS countdown progress bar.
    /// </summary>
    int ShowSequence { get; }

    /// <summary>Auto-dismiss duration (10 seconds by default).</summary>
    TimeSpan DisplayDuration { get; }

    /// <summary>Raised whenever <see cref="IsVisible"/> or <see cref="ShowSequence"/> changes.</summary>
    event Action? StateChanged;

    /// <summary>
    /// Shows the toast (or resets its 10-second auto-dismiss timer if already visible).
    /// No-op when <see cref="IsEnabled"/> is <c>false</c>.
    /// </summary>
    void Show();

    /// <summary>Immediately hides the toast and cancels any pending auto-dismiss timer.</summary>
    void Dismiss();
}

/// <summary>
/// Default implementation of <see cref="IOfflineAppToastService"/> managing a thread-safe,
/// cancellable 10-second auto-dismiss timer with zero <c>async void</c> handlers.
/// </summary>
public sealed class OfflineAppToastService : IOfflineAppToastService
{
    /// <summary>Default display duration before automatic dismissal (10 seconds).</summary>
    public static readonly TimeSpan DefaultDisplayDuration = TimeSpan.FromSeconds(10);

    /// <summary>Synchronization lock protecting timer replacement and disposal state.</summary>
    private readonly Lock _gate = new();

    /// <summary>Active cancellation token source for the currently scheduled auto-dismiss delay.</summary>
    private CancellationTokenSource? _dismissCts;

    /// <summary>Guards against mutating state or starting new timers after disposal.</summary>
    private bool _disposed;

    /// <summary>
    /// Creates a new <see cref="OfflineAppToastService"/>.
    /// </summary>
    /// <param name="isWebHost">
    /// <c>true</c> when hosted in Blazor WebAssembly; <c>false</c> when hosted in WinUI 3 desktop.
    /// </param>
    /// <param name="displayDuration">
    /// Optional custom auto-dismiss duration (defaults to <see cref="DefaultDisplayDuration"/>, 10s).
    /// </param>
    public OfflineAppToastService(bool isWebHost, TimeSpan? displayDuration = null)
    {
        IsEnabled = isWebHost;
        DisplayDuration = displayDuration is { TotalMilliseconds: > 0 } custom
            ? custom
            : DefaultDisplayDuration;
    }

    /// <inheritdoc />
    public bool IsEnabled { get; }

    /// <inheritdoc />
    public bool IsVisible { get; private set; }

    /// <inheritdoc />
    public int ShowSequence { get; private set; }

    /// <inheritdoc />
    public TimeSpan DisplayDuration { get; }

    /// <inheritdoc />
    public event Action? StateChanged;

    /// <inheritdoc />
    public void Show()
    {
        if (!IsEnabled)
        {
            return;
        }

        CancellationTokenSource nextCts;
        int sequence;

        // Step 1: Atomically cancel any previous timer and arm a fresh 10-second countdown.
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            CancelAndDisposeTimerUnsafe();
            nextCts = new CancellationTokenSource();
            _dismissCts = nextCts;
            ShowSequence++;
            sequence = ShowSequence;
            IsVisible = true;
        }

        // Step 2: Notify subscribed UI components immediately so the toast renders and resets animation.
        StateChanged?.Invoke();

        // Step 3: Schedule non-blocking auto-dismiss after DisplayDuration without using async void.
        _ = AutoDismissAfterDelayAsync(nextCts, sequence);
    }

    /// <inheritdoc />
    public void Dismiss()
    {
        bool changed;
        lock (_gate)
        {
            CancelAndDisposeTimerUnsafe();
            changed = IsVisible;
            IsVisible = false;
        }

        if (changed)
        {
            StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// Awaits <see cref="DisplayDuration"/> and hides the toast only if no newer <see cref="Show"/>
    /// or <see cref="Dismiss"/> call superseded <paramref name="expectedSequence"/>.
    /// </summary>
    private async Task AutoDismissAfterDelayAsync(CancellationTokenSource cts, int expectedSequence)
    {
        try
        {
            await Task.Delay(DisplayDuration, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        bool shouldNotify = false;
        lock (_gate)
        {
            if (!_disposed && IsVisible && ShowSequence == expectedSequence)
            {
                IsVisible = false;
                if (ReferenceEquals(_dismissCts, cts))
                {
                    _dismissCts = null;
                }

                shouldNotify = true;
            }
        }

        cts.Dispose();

        if (shouldNotify)
        {
            StateChanged?.Invoke();
        }
    }

    /// <summary>Cancels and disposes the active timer CTS; caller must hold <see cref="_gate"/>.</summary>
    private void CancelAndDisposeTimerUnsafe()
    {
        if (_dismissCts is null)
        {
            return;
        }

        try
        {
            _dismissCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by a racing auto-dismiss completion.
        }
        finally
        {
            _dismissCts.Dispose();
            _dismissCts = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            IsVisible = false;
            CancelAndDisposeTimerUnsafe();
        }
    }
}
