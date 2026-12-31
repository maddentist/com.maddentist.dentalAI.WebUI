using System.Net;
using System.Text;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="SupporterPreferences"/> email normalization &amp; boolean-only local
/// persistence and <see cref="SupporterVerificationService"/> HTTP verification and offline degradation.
/// </summary>
public sealed class SupporterVerificationTests
{
    /// <summary>In-memory <see cref="IAppSettingsService"/> double verifying no raw emails are stored.</summary>
    private sealed class InMemoryAppSettings : IAppSettingsService
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Task<string?> GetAsync(string key) =>
            Task.FromResult(Values.TryGetValue(key, out var val) ? val : null);

        public Task SetAsync(string key, string value)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    /// <summary>Stub HTTP message handler recording request payloads and returning scripted responses.</summary>
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return responder(request);
        }
    }

    /// <summary>Verifies email trimming, lowercasing, and rejection of malformed or oversized inputs.</summary>
    [Theory]
    [InlineData("  Dr.Smith@Clinic.ORG ", "dr.smith@clinic.org")]
    [InlineData("user+tag@example.co.uk", "user+tag@example.co.uk")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("not-an-email", null)]
    [InlineData("missing@domain", null)]
    [InlineData("bad space@example.com", null)]
    public void NormalizeAndValidateEmail_HandlesValidAndInvalidInputs(string input, string? expected)
    {
        Assert.Equal(expected, SupporterPreferences.NormalizeAndValidateEmail(input));
    }

    /// <summary>Verifies that <see cref="SupporterPreferences"/> stores only a boolean flag and defaults to false.</summary>
    [Fact]
    public async Task SupporterPreferences_PersistsBooleanOnly()
    {
        var settings = new InMemoryAppSettings();
        Assert.False(await SupporterPreferences.IsUnlockedAsync(settings));

        await SupporterPreferences.SaveUnlockedAsync(settings, unlocked: true);
        Assert.True(await SupporterPreferences.IsUnlockedAsync(settings));
        Assert.Single(settings.Values);
        Assert.Equal("true", settings.Values[SupporterPreferences.SupporterUnlockedKey]);

        await SupporterPreferences.SaveUnlockedAsync(settings, unlocked: false);
        Assert.False(await SupporterPreferences.IsUnlockedAsync(settings));
    }

    /// <summary>Verifies that malformed emails fail fast with zero outbound HTTP calls.</summary>
    [Fact]
    public async Task VerifyEmailAsync_InvalidEmail_MakesZeroNetworkRequests()
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(handler);
        using var service = new SupporterVerificationService(http, "https://example.workers.dev/verify");

        var status = await service.VerifyEmailAsync("invalid-email");

        Assert.Equal(SupporterVerificationStatus.InvalidEmail, status);
        Assert.Equal(0, handler.RequestCount);
    }

    /// <summary>Verifies HTTP 200 responses with <c>supported: true</c> and <c>supported: false</c>.</summary>
    [Fact]
    public async Task VerifyEmailAsync_MapsSupportedAndNotFoundResponses()
    {
        var supportedFlag = true;
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                supportedFlag ? """{"supported":true}""" : """{"supported":false}""",
                Encoding.UTF8,
                "application/json")
        });
        using var http = new HttpClient(handler);
        using var service = new SupporterVerificationService(http, "https://example.workers.dev/verify");

        var ok = await service.VerifyEmailAsync("  Donor@Example.COM ");
        Assert.Equal(SupporterVerificationStatus.Verified, ok);
        Assert.Contains("donor@example.com", handler.LastRequestBody, StringComparison.Ordinal);

        supportedFlag = false;
        var notFound = await service.VerifyEmailAsync("other@example.com");
        Assert.Equal(SupporterVerificationStatus.NotFound, notFound);
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>Verifies offline network exceptions and HTTP 5xx responses degrade cleanly to OfflineOrUnavailable.</summary>
    [Fact]
    public async Task VerifyEmailAsync_OfflineOrServerError_ReturnsOfflineOrUnavailable()
    {
        var throwError = true;
        using var handler = new StubHttpMessageHandler(_ =>
        {
            if (throwError)
            {
                throw new HttpRequestException("Simulated offline workstation");
            }

            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        using var http = new HttpClient(handler);
        using var service = new SupporterVerificationService(http, "https://example.workers.dev/verify");

        Assert.Equal(SupporterVerificationStatus.OfflineOrUnavailable, await service.VerifyEmailAsync("donor@example.com"));

        throwError = false;
        Assert.Equal(SupporterVerificationStatus.OfflineOrUnavailable, await service.VerifyEmailAsync("donor@example.com"));
    }
}
