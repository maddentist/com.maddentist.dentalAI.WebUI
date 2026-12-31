namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Coordinates the non-dismissible 5-second Buy Me a Coffee support toast shown after every
/// completed AI inference on both WebAssembly and WinUI 3, with built-in supporter suppression
/// support for verified donors.
/// </summary>
public interface ISupportToastService : IDisposable
{
    /// <summary>
    /// <c>true</c> when the user has unlocked supporter status (e.g., after a verified Buy Me a Coffee
    /// donation), suppressing the post-inference support toast.
    /// </summary>
    bool IsSuppressed { get; }

    /// <summary><c>true</c> while the 5-second support toast is currently visible on screen.</summary>
    bool IsVisible { get; }

    /// <summary>
    /// Monotonic counter incremented on every <see cref="Show"/> call so the UI cleanly resets
    /// its 5-second CSS countdown progress bar when re-triggered.
    /// </summary>
    int ShowSequence { get; }

    /// <summary>Display duration before automatic dismissal (5 seconds by default).</summary>
    TimeSpan DisplayDuration { get; }

    /// <summary>Raised whenever <see cref="IsVisible"/>, <see cref="ShowSequence"/>, or <see cref="IsSuppressed"/> changes.</summary>
    event Action? StateChanged;

    /// <summary>
    /// Displays the non-dismissible support toast for <see cref="DisplayDuration"/> (5 seconds).
    /// No-op when <see cref="IsSuppressed"/> is <c>true</c>.
    /// </summary>
    void Show();

    /// <summary>
    /// Enables or disables suppression of the post-inference support toast (hiding any active toast
    /// immediately when <paramref name="suppressed"/> is <c>true</c>).
    /// </summary>
    /// <param name="suppressed"><c>true</c> to suppress future support toasts; <c>false</c> to re-enable them.</param>
    void SetSuppressed(bool suppressed);
}

/// <summary>
/// Default implementation of <see cref="ISupportToastService"/> managing a thread-safe,
/// cancellable 5-second timer with zero <c>async void</c> handlers.
/// </summary>
public sealed class SupportToastService : ISupportToastService
{
    /// <summary>Default display duration before automatic dismissal (5 seconds).</summary>
    public static readonly TimeSpan DefaultDisplayDuration = TimeSpan.FromSeconds(5);

    /// <summary>Synchronization lock protecting timer replacement, suppression, and disposal state.</summary>
    private readonly Lock _gate = new();

    /// <summary>Active cancellation token source for the scheduled 5-second auto-hide delay.</summary>
    private CancellationTokenSource? _hideCts;

    /// <summary>Guards against mutating state or starting new timers after disposal.</summary>
    private bool _disposed;

    /// <summary>
    /// Creates a new <see cref="SupportToastService"/>.
    /// </summary>
    /// <param name="displayDuration">
    /// Optional custom auto-hide duration (defaults to <see cref="DefaultDisplayDuration"/>, 5 seconds).
    /// </param>
    public SupportToastService(TimeSpan? displayDuration = null)
    {
        DisplayDuration = displayDuration is { TotalMilliseconds: > 0 } custom
            ? custom
            : DefaultDisplayDuration;
    }

    /// <inheritdoc />
    public bool IsSuppressed { get; private set; }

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
        CancellationTokenSource nextCts;
        int sequence;

        // Step 1: Atomically verify suppression/disposal state and arm a fresh 5-second countdown.
        lock (_gate)
        {
            if (_disposed || IsSuppressed)
            {
                return;
            }

            CancelAndDisposeTimerUnsafe();
            nextCts = new CancellationTokenSource();
            _hideCts = nextCts;
            ShowSequence++;
            sequence = ShowSequence;
            IsVisible = true;
        }

        // Step 2: Notify subscribed UI components immediately so the toast renders and restarts animation.
        StateChanged?.Invoke();

        // Step 3: Schedule non-blocking auto-hide after DisplayDuration without using async void.
        _ = AutoHideAfterDelayAsync(nextCts, sequence);
    }

    /// <inheritdoc />
    public void SetSuppressed(bool suppressed)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            changed = IsSuppressed != suppressed;
            IsSuppressed = suppressed;

            if (suppressed)
            {
                CancelAndDisposeTimerUnsafe();
                if (IsVisible)
                {
                    IsVisible = false;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// Awaits <see cref="DisplayDuration"/> and hides the toast only if no newer <see cref="Show"/>
    /// or <see cref="SetSuppressed"/> call superseded <paramref name="expectedSequence"/>.
    /// </summary>
    private async Task AutoHideAfterDelayAsync(CancellationTokenSource cts, int expectedSequence)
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
                if (ReferenceEquals(_hideCts, cts))
                {
                    _hideCts = null;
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
        if (_hideCts is null)
        {
            return;
        }

        try
        {
            _hideCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by a racing auto-hide completion.
        }
        finally
        {
            _hideCts.Dispose();
            _hideCts = null;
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
