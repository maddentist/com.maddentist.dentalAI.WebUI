using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="OfflineAppToastService"/> host gating (WebAssembly vs. WinUI),
/// 10-second default duration, auto-dismiss, manual dismissal, timer reset on re-trigger, and safe disposal.
/// </summary>
public sealed class OfflineAppToastServiceTests
{
    /// <summary>
    /// Verifies that the default auto-dismiss duration is strictly 10 seconds.
    /// </summary>
    [Fact]
    public void DefaultDisplayDuration_IsTenSeconds()
    {
        using var service = new OfflineAppToastService(isWebHost: true);
        Assert.Equal(TimeSpan.FromSeconds(10), service.DisplayDuration);
        Assert.True(service.IsEnabled);
        Assert.False(service.IsVisible);
    }

    /// <summary>
    /// Verifies that on the WinUI desktop host (<c>isWebHost: false</c>), <see cref="OfflineAppToastService.Show"/>
    /// is a strict no-op and never raises <see cref="OfflineAppToastService.StateChanged"/>.
    /// </summary>
    [Fact]
    public void Show_OnDesktopHost_IsNoOp()
    {
        using var service = new OfflineAppToastService(isWebHost: false);
        var notifications = 0;
        service.StateChanged += () => notifications++;

        service.Show();

        Assert.False(service.IsEnabled);
        Assert.False(service.IsVisible);
        Assert.Equal(0, service.ShowSequence);
        Assert.Equal(0, notifications);
    }

    /// <summary>
    /// Verifies that on WebAssembly (<c>isWebHost: true</c>), <see cref="OfflineAppToastService.Show"/>
    /// displays the toast immediately and auto-dismisses it once <see cref="OfflineAppToastService.DisplayDuration"/> elapses.
    /// </summary>
    [Fact]
    public async Task Show_OnWebHost_BecomesVisibleAndAutoDismisses()
    {
        using var service = new OfflineAppToastService(isWebHost: true, displayDuration: TimeSpan.FromMilliseconds(90));
        var hiddenTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.StateChanged += () =>
        {
            if (!service.IsVisible)
            {
                hiddenTcs.TrySetResult();
            }
        };

        service.Show();
        Assert.True(service.IsVisible);
        Assert.Equal(1, service.ShowSequence);

        // Wait deterministically for the auto-dismiss event (WaitAsync avoids leaking a Task.Delay timer).
        await hiddenTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(service.IsVisible);
    }

    /// <summary>
    /// Verifies that <see cref="OfflineAppToastService.Dismiss"/> immediately hides an active toast
    /// and cancels any scheduled auto-dismiss timer.
    /// </summary>
    [Fact]
    public void Dismiss_HidesVisibleToastImmediately()
    {
        using var service = new OfflineAppToastService(isWebHost: true, displayDuration: TimeSpan.FromSeconds(10));
        var notifications = 0;
        service.StateChanged += () => notifications++;

        service.Show();
        Assert.True(service.IsVisible);

        service.Dismiss();
        Assert.False(service.IsVisible);
        Assert.Equal(2, notifications);

        // Calling Dismiss again while already hidden is a no-op.
        service.Dismiss();
        Assert.Equal(2, notifications);
    }

    /// <summary>
    /// Verifies that calling <see cref="OfflineAppToastService.Show"/> again while already visible
    /// increments <see cref="OfflineAppToastService.ShowSequence"/> and restarts the countdown timer
    /// so the earlier timer cannot prematurely hide the toast.
    /// </summary>
    [Fact]
    public async Task Show_CalledAgainWhileVisible_ResetsTimerAndIncrementsSequence()
    {
        using var service = new OfflineAppToastService(isWebHost: true, displayDuration: TimeSpan.FromMilliseconds(180));
        service.Show();
        Assert.Equal(1, service.ShowSequence);

        // Wait roughly half the first window, then re-trigger Show() (simulating back-to-back inference).
        await Task.Delay(100);
        service.Show();
        Assert.Equal(2, service.ShowSequence);
        Assert.True(service.IsVisible);

        // Past the original 180ms deadline (200ms total), the toast must still be visible due to timer reset.
        await Task.Delay(100);
        Assert.True(service.IsVisible);
    }

    /// <summary>
    /// Verifies that calling <see cref="OfflineAppToastService.Dispose"/> hides the toast cleanly
    /// and ignores any subsequent <see cref="OfflineAppToastService.Show"/> calls.
    /// </summary>
    [Fact]
    public void Dispose_CancelsTimerAndIgnoresSubsequentShow()
    {
        var service = new OfflineAppToastService(isWebHost: true, displayDuration: TimeSpan.FromSeconds(10));
        service.Show();
        Assert.True(service.IsVisible);

        service.Dispose();
        Assert.False(service.IsVisible);

        service.Show();
        Assert.False(service.IsVisible);
    }
}
