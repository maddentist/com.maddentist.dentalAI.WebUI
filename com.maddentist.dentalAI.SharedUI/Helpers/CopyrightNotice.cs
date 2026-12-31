using System.Globalization;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Pure helper formatting DentalAI's copyright year range dynamically so the UI notice
/// displays the initial publication year (<c>2026</c>) during its first year and expands
/// automatically to <c>2026-YYYY</c> in subsequent years.
/// </summary>
public static class CopyrightNotice
{
    /// <summary>
    /// Initial year of publication and copyright inception for DentalAI.
    /// </summary>
    public const int InitialYear = 2026;

    /// <summary>
    /// Formats DentalAI's copyright year span relative to <see cref="InitialYear"/>.
    /// </summary>
    /// <param name="currentYear">Current calendar year (typically <see cref="DateTime.Now"/>.<see cref="DateTime.Year"/>).</param>
    /// <returns>
    /// <c>"2026"</c> when <paramref name="currentYear"/> is less than or equal to <see cref="InitialYear"/>;
    /// otherwise <c>"2026-{currentYear}"</c> (e.g., <c>"2026-2027"</c>).
    /// </returns>
    public static string FormatYearRange(int currentYear) =>
        FormatYearRange(InitialYear, currentYear);

    /// <summary>
    /// Formats a copyright year or inclusive range using invariant digits.
    /// Guards against backward or misconfigured system clocks by clamping to <paramref name="startYear"/>.
    /// </summary>
    /// <param name="startYear">Year of first publication.</param>
    /// <param name="currentYear">Current calendar year.</param>
    /// <returns>
    /// A single year string when <paramref name="currentYear"/> &lt;= <paramref name="startYear"/>,
    /// or <c>"{startYear}-{currentYear}"</c> when <paramref name="currentYear"/> &gt; <paramref name="startYear"/>.
    /// </returns>
    public static string FormatYearRange(int startYear, int currentYear) =>
        currentYear <= startYear
            ? startYear.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{startYear}-{currentYear}");
}
