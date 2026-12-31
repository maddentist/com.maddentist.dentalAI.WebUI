namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Functional project area associated with a DentalAI GitHub repository.
/// </summary>
public enum ContributorArea
{
    /// <summary>AI training, evaluation, and ONNX export pipeline (<c>DentalAI.train</c>).</summary>
    Ai,

    /// <summary>Cross-platform Blazor WebAssembly &amp; WinUI 3 client application (<c>dentalAI.UI</c>).</summary>
    Ui
}

/// <summary>
/// Descriptor pairing a GitHub <c>owner/repo</c> slug with the <see cref="ContributorArea"/> it belongs to.
/// </summary>
/// <param name="Slug">GitHub repository slug in <c>owner/repo</c> format.</param>
/// <param name="Area">Project area credited to contributors of this repository.</param>
public sealed record GitHubRepositoryTarget(string Slug, ContributorArea Area);

/// <summary>
/// Minimal raw contributor record deserialized from GitHub's REST Contributors API.
/// Intentionally captures ONLY the public GitHub <c>login</c> (pseudo), profile URL,
/// contribution count, account type, and repository <see cref="ContributorArea"/>
/// so no personal names or emails are ever retrieved.
/// </summary>
/// <param name="Login">Public GitHub username (pseudo).</param>
/// <param name="ProfileUrl">Public GitHub profile URL (e.g., <c>https://github.com/maddentist</c>).</param>
/// <param name="Contributions">Number of commits attributed by GitHub in a repository.</param>
/// <param name="AccountType">GitHub account type (e.g., <c>"User"</c> or <c>"Bot"</c>).</param>
/// <param name="Area">Project area (AI or UI) of the repository this record came from.</param>
public sealed record RawGitHubContributor(
    string? Login,
    string? ProfileUrl,
    int Contributions,
    string? AccountType,
    ContributorArea Area);

/// <summary>
/// Privacy-preserving contributor entry displayed inside DentalAI's Notice, Authorship &amp; Attributions dialog.
/// </summary>
/// <param name="Login">Public GitHub username (pseudo).</param>
/// <param name="DisplayName">
/// Formatted display string: <see cref="ContributorCatalog.LeadAuthorDisplayName"/> for <c>maddentist</c>,
/// and strictly the GitHub username (pseudo) for all other contributors to preserve anonymity.
/// </param>
/// <param name="ProfileUrl">Public GitHub profile link for the contributor.</param>
/// <param name="Contributions">Combined commit count across DentalAI repositories (0 when offline fallback is used).</param>
/// <param name="IsLeadAuthor"><c>true</c> for the lead author (<c>maddentist</c>); <c>false</c> for all other contributors.</param>
/// <param name="ContributedToAi"><c>true</c> when the contributor has commits in the AI training repository.</param>
/// <param name="ContributedToUi"><c>true</c> when the contributor has commits in the UI/inference repository.</param>
public sealed record ContributorEntry(
    string Login,
    string DisplayName,
    string ProfileUrl,
    int Contributions,
    bool IsLeadAuthor,
    bool ContributedToAi,
    bool ContributedToUi);

/// <summary>
/// Pure helper encapsulating DentalAI's GitHub contributor attribution and anonymity rules:
/// credits <c>maddentist</c> by full academic/clinical title while preserving strict anonymity
/// (GitHub username only) for all other contributors, and tracks AI vs. UI repository contributions.
/// </summary>
public static class ContributorCatalog
{
    /// <summary>GitHub username of DentalAI's lead author and maintainer.</summary>
    public const string LeadAuthorLogin = "maddentist";

    /// <summary>Full credited display name for <see cref="LeadAuthorLogin"/>.</summary>
    public const string LeadAuthorDisplayName = "Mathieu A. Derbanne DDS, MS, PhD (maddentist)";

    /// <summary>Public GitHub profile URL for <see cref="LeadAuthorLogin"/>.</summary>
    public const string LeadAuthorProfileUrl = "https://github.com/maddentist";

    /// <summary>
    /// GitHub repositories queried when compiling DentalAI's unified contributor list,
    /// tagged by functional area (<see cref="ContributorArea.Ui"/> vs. <see cref="ContributorArea.Ai"/>).
    /// </summary>
    public static IReadOnlyList<GitHubRepositoryTarget> GitHubRepositories { get; } =
    [
        new("maddentist/com.maddentist.dentalAI.WebUI", ContributorArea.Ui),
        new("maddentist/dentalAI", ContributorArea.Ai)
    ];

    /// <summary>
    /// Guaranteed fallback contributor list used when offline, rate-limited, or when repositories are private.
    /// </summary>
    public static IReadOnlyList<ContributorEntry> FallbackContributors { get; } =
    [
        new(
            Login: LeadAuthorLogin,
            DisplayName: LeadAuthorDisplayName,
            ProfileUrl: LeadAuthorProfileUrl,
            Contributions: 0,
            IsLeadAuthor: true,
            ContributedToAi: true,
            ContributedToUi: true)
    ];

    /// <summary>
    /// Formats the public attribution label for a GitHub username while enforcing anonymity rules.
    /// </summary>
    /// <param name="githubLogin">GitHub username (pseudo).</param>
    /// <returns>
    /// <see cref="LeadAuthorDisplayName"/> for <c>maddentist</c> (case-insensitive),
    /// or the trimmed GitHub username alone for every other contributor.
    /// </returns>
    public static string FormatDisplayName(string githubLogin)
    {
        var trimmed = githubLogin?.Trim() ?? string.Empty;
        return string.Equals(trimmed, LeadAuthorLogin, StringComparison.OrdinalIgnoreCase)
            ? LeadAuthorDisplayName
            : trimmed;
    }

    /// <summary>
    /// Determines whether a GitHub contributor entry represents an automated bot account
    /// that should be excluded from human contributor credits.
    /// </summary>
    /// <param name="login">GitHub username.</param>
    /// <param name="accountType">GitHub account type (e.g., <c>"User"</c>, <c>"Bot"</c>).</param>
    /// <returns><c>true</c> if the account is a bot; otherwise <c>false</c>.</returns>
    public static bool IsBotAccount(string? login, string? accountType)
    {
        if (string.Equals(accountType?.Trim(), "Bot", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var trimmed = login?.Trim() ?? string.Empty;
        return trimmed.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "dependabot", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Merges raw GitHub contributor records across AI and UI repositories, filters out bots,
    /// ensures <see cref="LeadAuthorLogin"/> is always present and pinned first, tracks AI/UI
    /// contribution area flags, and formats every other contributor strictly by their GitHub pseudo.
    /// </summary>
    /// <param name="rawContributors">Raw contributor entries gathered from one or more GitHub repositories.</param>
    /// <returns>Deduplicated, deterministically ordered list of <see cref="ContributorEntry"/> items.</returns>
    public static IReadOnlyList<ContributorEntry> MergeAndSort(IEnumerable<RawGitHubContributor> rawContributors)
    {
        ArgumentNullException.ThrowIfNull(rawContributors);

        var merged = new Dictionary<string, (string Login, string ProfileUrl, int Contributions, bool Ai, bool Ui)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawContributors)
        {
            if (raw is null || string.IsNullOrWhiteSpace(raw.Login))
            {
                continue;
            }

            if (IsBotAccount(raw.Login, raw.AccountType))
            {
                continue;
            }

            var login = raw.Login.Trim();
            var profileUrl = ResolveSafeProfileUrl(login, raw.ProfileUrl);
            var count = Math.Max(0, raw.Contributions);
            var isAi = raw.Area == ContributorArea.Ai;
            var isUi = raw.Area == ContributorArea.Ui;

            if (merged.TryGetValue(login, out var existing))
            {
                merged[login] = (
                    existing.Login,
                    existing.ProfileUrl,
                    existing.Contributions + count,
                    existing.Ai || isAi,
                    existing.Ui || isUi);
            }
            else
            {
                merged[login] = (login, profileUrl, count, isAi, isUi);
            }
        }

        // Always guarantee the lead author is present with both AI & UI areas credited.
        if (!merged.ContainsKey(LeadAuthorLogin))
        {
            merged[LeadAuthorLogin] = (LeadAuthorLogin, LeadAuthorProfileUrl, 0, Ai: true, Ui: true);
        }

        // Build final entries with lead author pinned first, followed by highest contributors then alphabetical login.
        return merged.Values
            .Select(item =>
            {
                var isLead = string.Equals(item.Login, LeadAuthorLogin, StringComparison.OrdinalIgnoreCase);
                return new ContributorEntry(
                    Login: isLead ? LeadAuthorLogin : item.Login,
                    DisplayName: FormatDisplayName(item.Login),
                    ProfileUrl: item.ProfileUrl,
                    Contributions: item.Contributions,
                    IsLeadAuthor: isLead,
                    ContributedToAi: isLead ? true : item.Ai,
                    ContributedToUi: isLead ? true : item.Ui);
            })
            .OrderByDescending(c => c.IsLeadAuthor)
            .ThenByDescending(c => c.Contributions)
            .ThenBy(c => c.Login, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Ensures a contributor profile link is a valid HTTPS GitHub URL, falling back to
    /// <c>https://github.com/{login}</c> if the API field is absent or non-HTTPS.
    /// </summary>
    /// <param name="login">Trimmed GitHub username.</param>
    /// <param name="rawUrl">Optional URL returned by GitHub's API.</param>
    /// <returns>Safe HTTPS GitHub profile URL.</returns>
    private static string ResolveSafeProfileUrl(string login, string? rawUrl)
    {
        if (!string.IsNullOrWhiteSpace(rawUrl)
            && Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return uri.AbsoluteUri;
        }

        return $"https://github.com/{Uri.EscapeDataString(login)}";
    }
}
