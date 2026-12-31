using com.maddentist.dentalAI.SharedUI.Helpers;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Fetches and caches verbatim plain-text license documents from their official SPDX raw text URLs
/// for display inside DentalAI's Notice, Authorship &amp; Attributions modal dialog.
/// </summary>
public interface ILicenseTextService
{
    /// <summary>
    /// Retrieves the full plain-text content of <paramref name="license"/> from its configured
    /// <see cref="LicenseDefinition.RawTextUrl"/>, returning a cached copy on subsequent requests.
    /// </summary>
    /// <param name="license">License metadata containing the SPDX identifier and raw plain-text URL.</param>
    /// <param name="cancellationToken">Optional cancellation token to abort the HTTP request.</param>
    /// <returns>
    /// The trimmed license text if fetched successfully, or <c>null</c> if the network request fails,
    /// times out, or returns an unsuccessful HTTP status (allowing the UI to show an offline fallback).
    /// </returns>
    Task<string?> GetLicenseTextAsync(LicenseDefinition license, CancellationToken cancellationToken = default);
}
