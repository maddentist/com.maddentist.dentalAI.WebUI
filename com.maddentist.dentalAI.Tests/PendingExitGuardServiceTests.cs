using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="PendingExitGuardService"/> ensuring pending reviews intercept close
/// unless explicitly bypassed once.
/// </summary>
public sealed class PendingExitGuardServiceTests
{
    [Fact]
    public void ShouldInterceptClose_ReturnsFalseWhenNoPendingStudies()
    {
        var guard = new PendingExitGuardService { PendingCount = 0 };
        Assert.False(guard.ShouldInterceptClose());
    }

    [Fact]
    public void ShouldInterceptClose_ReturnsTrueWhenPendingStudiesExist()
    {
        var guard = new PendingExitGuardService { PendingCount = 2 };
        Assert.True(guard.ShouldInterceptClose());
    }

    [Fact]
    public void AllowNextClose_BypassesExactlyOneCloseAttempt()
    {
        var guard = new PendingExitGuardService { PendingCount = 1 };
        guard.AllowNextClose();

        Assert.False(guard.ShouldInterceptClose());
        Assert.True(guard.ShouldInterceptClose());
    }
}
