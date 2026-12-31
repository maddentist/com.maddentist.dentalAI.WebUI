using com.maddentist.dentalAI.SharedUI.Helpers;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Fetches and caches DentalAI's GitHub contributors across both repositories while preserving
/// contributor anonymity (GitHub username only for everyone except the lead author).
/// </summary>
public interface IGitHubContributorsService
{
    /// <summary>
    /// Retrieves the merged, privacy-preserving list of GitHub contributors for DentalAI.
    /// Falls back gracefully to <see cref="ContributorCatalog.FallbackContributors"/> when offline,
    /// rate-limited, or when repositories are private.
    /// </summary>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Ordered list of <see cref="ContributorEntry"/> items with the lead author first.</returns>
    Task<IReadOnlyList<ContributorEntry>> GetContributorsAsync(CancellationToken cancellationToken = default);
}
