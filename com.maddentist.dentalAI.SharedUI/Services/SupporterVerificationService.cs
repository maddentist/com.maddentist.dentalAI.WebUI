using System.Net.Http.Json;
using System.Text.Json.Serialization;
using com.maddentist.dentalAI.SharedUI.Helpers;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Outcome of a one-time Buy Me a Coffee supporter verification check.
/// </summary>
public enum SupporterVerificationStatus
{
    /// <summary>A matching Buy Me a Coffee donation hash was confirmed.</summary>
    Verified,

    /// <summary>No matching donation was found for the submitted email address.</summary>
    NotFound,

    /// <summary>The entered text is not a syntactically valid email address (no network call made).</summary>
    InvalidEmail,

    /// <summary>The verification endpoint could not be reached (offline or temporary server error).</summary>
    OfflineOrUnavailable
}

/// <summary>
/// Performs an optional, user-initiated one-time verification check against DentalAI's
/// privacy-preserving supporter endpoint to disable the post-inference reminder toast.
/// </summary>
public interface ISupporterVerificationService : IDisposable
{
    /// <summary>
    /// Verifies once over HTTPS whether a Buy Me a Coffee donation is registered for
    /// <paramref name="email"/> (server checks a salted one-way hash and never stores the raw email).
    /// </summary>
    /// <param name="email">Email address used on Buy Me a Coffee.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Structured <see cref="SupporterVerificationStatus"/> outcome.</returns>
    Task<SupporterVerificationStatus> VerifyEmailAsync(
        string? email,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Default HTTP implementation of <see cref="ISupporterVerificationService"/>.
/// Makes zero background or startup network requests; called exclusively when a user submits
/// their email in the supporter verification form.
/// </summary>
public sealed class SupporterVerificationService : ISupporterVerificationService
{
    /// <summary>HTTP client used exclusively for user-initiated one-time verification requests.</summary>
    private readonly HttpClient _httpClient;

    /// <summary>Tracks whether this instance owns and must dispose <see cref="_httpClient"/>.</summary>
    private readonly bool _ownsHttpClient;

    /// <summary>Verification endpoint URI (defaults to <see cref="AttributionCatalog.SupporterVerifyEndpointUrl"/>).</summary>
    private readonly Uri _endpointUri;

    /// <summary>Guards against double disposal.</summary>
    private bool _disposed;

    /// <summary>Request body DTO serialized to JSON for <c>POST /verify</c>.</summary>
    private sealed record VerifyRequestDto([property: JsonPropertyName("email")] string Email);

    /// <summary>Response body DTO returned by <c>POST /verify</c>.</summary>
    private sealed record VerifyResponseDto([property: JsonPropertyName("supported")] bool Supported);

    /// <summary>
    /// Creates a new <see cref="SupporterVerificationService"/> with an optional injected <see cref="HttpClient"/>
    /// and endpoint URL (primarily for deterministic unit testing).
    /// </summary>
    /// <param name="httpClient">Optional custom <see cref="HttpClient"/>; when omitted, an owned 10s-timeout client is created.</param>
    /// <param name="endpointUrl">Optional endpoint URL override; defaults to <see cref="AttributionCatalog.SupporterVerifyEndpointUrl"/>.</param>
    public SupporterVerificationService(HttpClient? httpClient = null, string? endpointUrl = null)
    {
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            _ownsHttpClient = true;
        }

        _endpointUri = new Uri(endpointUrl ?? AttributionCatalog.SupporterVerifyEndpointUrl, UriKind.Absolute);
    }

    /// <inheritdoc />
    public async Task<SupporterVerificationStatus> VerifyEmailAsync(
        string? email,
        CancellationToken cancellationToken = default)
    {
        // Step 1: Validate locally first so malformed inputs never trigger an outbound request.
        var normalized = SupporterPreferences.NormalizeAndValidateEmail(email);
        if (normalized is null)
        {
            return SupporterVerificationStatus.InvalidEmail;
        }

        try
        {
            // Step 2: Send one-time HTTPS POST; the server hashes with its private salt and discards the email.
            using var response = await _httpClient.PostAsJsonAsync(
                _endpointUri,
                new VerifyRequestDto(normalized),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return SupporterVerificationStatus.OfflineOrUnavailable;
            }

            var payload = await response.Content
                .ReadFromJsonAsync<VerifyResponseDto>(cancellationToken)
                .ConfigureAwait(false);

            return payload is { Supported: true }
                ? SupporterVerificationStatus.Verified
                : SupporterVerificationStatus.NotFound;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or NotSupportedException or System.Text.Json.JsonException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(SupporterVerificationService), "verify_supporter", ex);
            // Offline workstations, timeouts, or blocked networks degrade gracefully without crashing.
            return SupporterVerificationStatus.OfflineOrUnavailable;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
