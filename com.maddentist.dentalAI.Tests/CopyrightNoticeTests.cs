using com.maddentist.dentalAI.SharedUI.Helpers;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="CopyrightNotice.FormatYearRange(int)"/> and
/// <see cref="CopyrightNotice.FormatYearRange(int, int)"/> across initial, future,
/// and misconfigured past system clock years.
/// </summary>
public sealed class CopyrightNoticeTests
{
    /// <summary>
    /// Verifies that the copyright year displays a single year in 2026 (or earlier if the system clock
    /// is behind) and expands to an inclusive range (<c>2026-YYYY</c>) in subsequent years.
    /// </summary>
    [Theory]
    [InlineData(2024, "2026")]
    [InlineData(2025, "2026")]
    [InlineData(2026, "2026")]
    [InlineData(2027, "2026-2027")]
    [InlineData(2028, "2026-2028")]
    [InlineData(2035, "2026-2035")]
    public void FormatYearRange_ReturnsSingleYearOrInclusiveRange(int currentYear, string expected)
    {
        var formatted = CopyrightNotice.FormatYearRange(currentYear);

        Assert.Equal(expected, formatted);
    }
}
