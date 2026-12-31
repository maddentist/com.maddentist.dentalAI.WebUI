using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="SupportToastService"/> 5-second default duration, auto-hide,
/// supporter suppression gating, timer reset on re-trigger, and safe disposal.
/// </summary>
public sealed class SupportToastServiceTests
{
    /// <summary>
    /// Verifies that the default display duration is strictly 5 seconds and suppression is initially disabled.
    /// </summary>
    [Fact]
    public void DefaultDisplayDuration_IsFiveSeconds()
    {
        using var service = new SupportToastService();
        Assert.Equal(TimeSpan.FromSeconds(5), service.DisplayDuration);
        Assert.False(service.IsSuppressed);
        Assert.False(service.IsVisible);
        Assert.Equal(0, service.ShowSequence);
    }

    /// <summary>
    /// Verifies that <see cref="SupportToastService.Show"/> displays the toast immediately and
    /// automatically hides it once <see cref="SupportToastService.DisplayDuration"/> elapses.
    /// </summary>
    [Fact]
    public async Task Show_BecomesVisibleAndAutoHidesAfterDuration()
    {
        using var service = new SupportToastService(displayDuration: TimeSpan.FromMilliseconds(90));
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

        await hiddenTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(service.IsVisible);
    }

    /// <summary>
    /// Verifies that <see cref="SupportToastService.SetSuppressed"/> immediately hides an active toast
    /// and prevents subsequent <see cref="SupportToastService.Show"/> calls from displaying it.
    /// </summary>
    [Fact]
    public void SetSuppressed_HidesActiveToastAndBlocksFutureShows()
    {
        using var service = new SupportToastService(displayDuration: TimeSpan.FromSeconds(5));
        service.Show();
        Assert.True(service.IsVisible);

        service.SetSuppressed(true);
        Assert.True(service.IsSuppressed);
        Assert.False(service.IsVisible);

        var seqBefore = service.ShowSequence;
        service.Show();
        Assert.False(service.IsVisible);
        Assert.Equal(seqBefore, service.ShowSequence);

        // Re-enabling allows Show() to work again.
        service.SetSuppressed(false);
        service.Show();
        Assert.True(service.IsVisible);
        Assert.Equal(seqBefore + 1, service.ShowSequence);
    }

    /// <summary>
    /// Verifies that calling <see cref="SupportToastService.Show"/> again while visible increments
    /// <see cref="SupportToastService.ShowSequence"/> and extends the display window.
    /// </summary>
    [Fact]
    public async Task Show_CalledAgainWhileVisible_ResetsTimerAndIncrementsSequence()
    {
        using var service = new SupportToastService(displayDuration: TimeSpan.FromMilliseconds(180));
        service.Show();
        Assert.Equal(1, service.ShowSequence);

        await Task.Delay(100);
        service.Show();
        Assert.Equal(2, service.ShowSequence);
        Assert.True(service.IsVisible);

        await Task.Delay(100);
        Assert.True(service.IsVisible);
    }

    /// <summary>
    /// Verifies that <see cref="SupportToastService.Dispose"/> hides the toast and ignores future calls.
    /// </summary>
    [Fact]
    public void Dispose_HidesToastAndIgnoresSubsequentShow()
    {
        var service = new SupportToastService(displayDuration: TimeSpan.FromSeconds(5));
        service.Show();
        Assert.True(service.IsVisible);

        service.Dispose();
        Assert.False(service.IsVisible);

        service.Show();
        Assert.False(service.IsVisible);
    }
}
