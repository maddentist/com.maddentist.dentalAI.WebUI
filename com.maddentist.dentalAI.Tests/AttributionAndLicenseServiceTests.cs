using System.Net;
using System.Text;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="AttributionCatalog"/> metadata integrity (valid HTTPS links and
/// SPDX license resolution) and <see cref="LicenseTextService"/> HTTP fetching, caching, and offline fallback.
/// </summary>
public sealed class AttributionAndLicenseServiceTests
{
    /// <summary>
    /// Stub <see cref="HttpMessageHandler"/> recording outbound requests and returning a scripted response or exception.
    /// </summary>
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        /// <summary>Total number of outbound HTTP requests observed by this handler.</summary>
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
    /// Verifies that every software attribution entry resolves to a registered <see cref="LicenseDefinition"/>
    /// and that all project, official license, and SPDX raw-text URLs are valid absolute HTTPS URIs.
    /// </summary>
    [Fact]
    public void AttributionCatalog_AllEntriesHaveValidHttpsLinksAndResolvableLicenses()
    {
        Assert.NotEmpty(AttributionCatalog.Licenses);
        Assert.NotEmpty(AttributionCatalog.SoftwareAttributions);

        // Verify top-level scientific/project/support URLs.
        AssertHttpsUri(AttributionCatalog.DentalAiRepoUrl);
        AssertHttpsUri(AttributionCatalog.LatestGitHubReleaseUrl);
        Assert.EndsWith("/releases/latest", AttributionCatalog.LatestGitHubReleaseUrl, StringComparison.Ordinal);
        AssertHttpsUri(AttributionCatalog.DentexDatasetUrl);
        AssertHttpsUri(AttributionCatalog.DentexWinnerPaperUrl);
        AssertHttpsUri(AttributionCatalog.BuyMeACoffeeUrl);
        Assert.EndsWith("/maddentist", AttributionCatalog.BuyMeACoffeeUrl, StringComparison.Ordinal);
        AssertHttpsUri(AttributionCatalog.SupporterVerifyEndpointUrl);
        Assert.EndsWith("/verify", AttributionCatalog.SupporterVerifyEndpointUrl, StringComparison.Ordinal);

        // Verify every license definition carries valid official and SPDX raw-text URLs.
        foreach (var license in AttributionCatalog.Licenses.Values)
        {
            Assert.False(string.IsNullOrWhiteSpace(license.SpdxId));
            Assert.False(string.IsNullOrWhiteSpace(license.FullName));
            Assert.False(string.IsNullOrWhiteSpace(license.SummaryResourceKey));
            AssertHttpsUri(license.OfficialPageUrl);
            AssertHttpsUri(license.RawTextUrl);
        }

        // Verify every software attribution points to a valid project URL and known SPDX license.
        foreach (var entry in AttributionCatalog.SoftwareAttributions)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Name));
            Assert.False(string.IsNullOrWhiteSpace(entry.DescriptionResourceKey));
            AssertHttpsUri(entry.ProjectUrl);
            Assert.NotNull(AttributionCatalog.FindLicense(entry.LicenseSpdxId));
        }
    }

    /// <summary>
    /// Verifies that <see cref="LicenseTextService.GetLicenseTextAsync"/> downloads, trims, and caches
    /// the license text so subsequent clicks on the same license make zero extra HTTP requests.
    /// </summary>
    [Fact]
    public async Task GetLicenseTextAsync_FetchesTrimsAndCachesLicenseText()
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("  MIT License\nPermission is hereby granted...  ", Encoding.UTF8, "text/plain")
        });
        using var httpClient = new HttpClient(handler);
        using var service = new LicenseTextService(httpClient);
        var mit = AttributionCatalog.FindLicense("MIT")!;

        var first = await service.GetLicenseTextAsync(mit);
        var second = await service.GetLicenseTextAsync(mit);

        Assert.Equal("MIT License\nPermission is hereby granted...", first);
        Assert.Equal(first, second);
        Assert.Equal(1, handler.RequestCount);
    }

    /// <summary>
    /// Verifies that non-success HTTP statuses and network failures return <c>null</c> cleanly
    /// (without throwing or caching failures) so the UI renders its offline fallback and retry button.
    /// </summary>
    [Fact]
    public async Task GetLicenseTextAsync_ReturnsNullOnHttpOrNetworkFailureWithoutCaching()
    {
        var shouldThrow = false;
        using var handler = new StubHttpMessageHandler(_ =>
        {
            if (shouldThrow)
            {
                throw new HttpRequestException("Simulated offline network");
            }

            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        using var httpClient = new HttpClient(handler);
        using var service = new LicenseTextService(httpClient);
        var apache = AttributionCatalog.FindLicense(AttributionCatalog.Apache2SpdxId)!;

        // First call returns HTTP 503 -> returns null and is NOT cached.
        Assert.Null(await service.GetLicenseTextAsync(apache));

        // Second call throws HttpRequestException -> still returns null cleanly.
        shouldThrow = true;
        Assert.Null(await service.GetLicenseTextAsync(apache));
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>Asserts that <paramref name="url"/> parses as an absolute HTTPS URI.</summary>
    /// <param name="url">URL string to validate.</param>
    private static void AssertHttpsUri(string url)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri), $"Invalid URI: {url}");
        Assert.Equal(Uri.UriSchemeHttps, uri!.Scheme);
    }
}
