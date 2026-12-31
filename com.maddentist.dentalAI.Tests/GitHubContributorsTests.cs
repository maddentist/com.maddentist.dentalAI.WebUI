using System.Net;
using System.Text;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="ContributorCatalog"/> anonymity rules, bot filtering,
/// cross-repository merging, and <see cref="GitHubContributorsService"/> HTTP fetching,
/// caching, and offline fallback behavior.
/// </summary>
public sealed class GitHubContributorsTests
{
    /// <summary>Stub <see cref="HttpMessageHandler"/> recording requests and returning scripted responses.</summary>
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        /// <summary>Total number of HTTP requests sent through this handler.</summary>
        public int RequestCount { get; private set; }

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(responder(request));
        }
    }

    /// <summary>
    /// Verifies that <c>maddentist</c> is credited with full academic/clinical title while all
    /// other contributors are displayed strictly by their GitHub username (preserving anonymity).
    /// </summary>
    [Theory]
    [InlineData("maddentist", "Mathieu A. Derbanne DDS, MS, PhD (maddentist)")]
    [InlineData("MadDentist", "Mathieu A. Derbanne DDS, MS, PhD (maddentist)")]
    [InlineData("  maddentist  ", "Mathieu A. Derbanne DDS, MS, PhD (maddentist)")]
    [InlineData("octocat", "octocat")]
    [InlineData("  clinic-dev42  ", "clinic-dev42")]
    public void FormatDisplayName_CreditsLeadAuthorAndPreservesOthersAnonymity(string login, string expected)
    {
        Assert.Equal(expected, ContributorCatalog.FormatDisplayName(login));
    }

    /// <summary>
    /// Verifies cross-repository merging, AI/UI area flags, bot exclusion, lead-author pinning,
    /// and contribution ordering.
    /// </summary>
    [Fact]
    public void MergeAndSort_DeduplicatesFiltersBotsPinsLeadAuthorAndTracksAreas()
    {
        var raw = new RawGitHubContributor[]
        {
            new("colleague-a", "https://github.com/colleague-a", 4, "User", ContributorArea.Ui),
            new("dependabot[bot]", "https://github.com/apps/dependabot", 25, "Bot", ContributorArea.Ui),
            new("colleague-b", "https://github.com/colleague-b", 12, "User", ContributorArea.Ai),
            new("maddentist", "https://github.com/maddentist", 10, "User", ContributorArea.Ui),
            new("colleague-a", "https://github.com/colleague-a", 11, "User", ContributorArea.Ai), // 4 + 11 = 15 (both AI & UI)
            new("maddentist", "https://github.com/maddentist", 5, "User", ContributorArea.Ai)
        };

        var result = ContributorCatalog.MergeAndSort(raw);

        Assert.Equal(3, result.Count);

        // Lead author is always first with full credited name, both AI & UI areas, and summed commits.
        Assert.True(result[0].IsLeadAuthor);
        Assert.Equal("maddentist", result[0].Login);
        Assert.Equal(ContributorCatalog.LeadAuthorDisplayName, result[0].DisplayName);
        Assert.Equal(15, result[0].Contributions);
        Assert.True(result[0].ContributedToAi);
        Assert.True(result[0].ContributedToUi);

        // colleague-a contributed to both AI and UI repositories.
        Assert.False(result[1].IsLeadAuthor);
        Assert.Equal("colleague-a", result[1].DisplayName);
        Assert.Equal(15, result[1].Contributions);
        Assert.True(result[1].ContributedToAi);
        Assert.True(result[1].ContributedToUi);

        // colleague-b contributed only to the AI repository.
        Assert.False(result[2].IsLeadAuthor);
        Assert.Equal("colleague-b", result[2].DisplayName);
        Assert.Equal(12, result[2].Contributions);
        Assert.True(result[2].ContributedToAi);
        Assert.False(result[2].ContributedToUi);
    }

    /// <summary>
    /// Verifies that <see cref="GitHubContributorsService.GetContributorsAsync"/> queries both
    /// DentalAI repositories, merges anonymized contributors, and caches the result for the session.
    /// </summary>
    [Fact]
    public async Task GetContributorsAsync_FetchesMergesAndCachesAcrossRepositories()
    {
        using var handler = new StubHttpMessageHandler(req =>
        {
            var json = req.RequestUri!.AbsolutePath.Contains("WebUI", StringComparison.OrdinalIgnoreCase)
                ? """[{"login":"maddentist","html_url":"https://github.com/maddentist","contributions":40,"type":"User"},{"login":"dev-one","html_url":"https://github.com/dev-one","contributions":6,"type":"User"}]"""
                : """[{"login":"maddentist","html_url":"https://github.com/maddentist","contributions":20,"type":"User"},{"login":"dev-two","html_url":"https://github.com/dev-two","contributions":9,"type":"User"}]""";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });
        using var httpClient = new HttpClient(handler);
        using var service = new GitHubContributorsService(httpClient);

        var first = await service.GetContributorsAsync();
        var second = await service.GetContributorsAsync();

        Assert.Equal(3, first.Count);
        Assert.Equal(ContributorCatalog.LeadAuthorDisplayName, first[0].DisplayName);
        Assert.Equal(60, first[0].Contributions);
        Assert.True(first[0].ContributedToAi);
        Assert.True(first[0].ContributedToUi);

        // dev-two came from the AI repository only.
        Assert.Equal("dev-two", first[1].DisplayName);
        Assert.True(first[1].ContributedToAi);
        Assert.False(first[1].ContributedToUi);

        // dev-one came from the WebUI repository only.
        Assert.Equal("dev-one", first[2].DisplayName);
        Assert.False(first[2].ContributedToAi);
        Assert.True(first[2].ContributedToUi);

        // Second call hits the session cache (exactly 2 repo calls total, not 4).
        Assert.Same(first, second);
        Assert.Equal(ContributorCatalog.GitHubRepositories.Count, handler.RequestCount);
    }

    /// <summary>
    /// Verifies that when GitHub is unreachable or returns HTTP 404/403 (e.g., private repos or offline),
    /// <see cref="GitHubContributorsService.GetContributorsAsync"/> falls back cleanly to the lead author.
    /// </summary>
    [Fact]
    public async Task GetContributorsAsync_FallsBackToLeadAuthor_WhenOfflineOrPrivate()
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var httpClient = new HttpClient(handler);
        using var service = new GitHubContributorsService(httpClient);

        var contributors = await service.GetContributorsAsync();

        Assert.Single(contributors);
        Assert.True(contributors[0].IsLeadAuthor);
        Assert.Equal(ContributorCatalog.LeadAuthorDisplayName, contributors[0].DisplayName);
    }
}
