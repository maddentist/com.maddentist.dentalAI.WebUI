using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Default HTTP client implementation of <see cref="IAnnotationReviewSubmissionService"/> communicating
/// with the private <c>dentalai-review</c> Cloudflare Worker.
/// Never transmits data unless <c>consentConfirmed</c> is explicitly <c>true</c>.
/// </summary>
public sealed class AnnotationReviewSubmissionService : IAnnotationReviewSubmissionService, IDisposable
{
    /// <summary>Default production endpoint of the DentalAI Annotation Review Worker.</summary>
    public const string DefaultEndpointUrl = "https://dentalai-review.maddentist.workers.dev";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly string _baseUrl;

    /// <summary>
    /// Initializes a new instance using an optional injected <see cref="HttpClient"/> and base URL.
    /// </summary>
    /// <param name="httpClient">Optional HTTP client (creates a dedicated 30s client when omitted).</param>
    /// <param name="baseUrl">Optional review Worker base URL override.</param>
    public AnnotationReviewSubmissionService(HttpClient? httpClient = null, string? baseUrl = null)
    {
        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _ownsClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsClient = false;
        }

        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultEndpointUrl : baseUrl).TrimEnd('/');
    }

    /// <inheritdoc />
    public async Task<ReviewCheckResult> CheckImageKnownAsync(string originalHash, CancellationToken cancellationToken = default)
    {
        var normalized = originalHash?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IsValidSha256Hex(normalized))
        {
            throw new ArgumentException("originalHash must be a 64-character SHA-256 hex digest.", nameof(originalHash));
        }

        using var response = await _httpClient.PostAsJsonAsync(
            $"{_baseUrl}/api/submissions/check",
            new { originalHash = normalized },
            JsonOptions,
            cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ReviewCheckResult>(JsonOptions, cancellationToken)
            .ConfigureAwait(false) ?? new ReviewCheckResult(false, null);
    }

    /// <inheritdoc />
    public async Task<ReviewSubmissionOutcome> SubmitForReviewAsync(
        string originalHash,
        RadiographRecord record,
        byte[]? anonymizedPngBytes,
        bool consentConfirmed,
        string? modelVersion = null,
        string? clientVersion = null,
        string? clientId = null,
        CancellationToken cancellationToken = default)
    {
        // Strict opt-in privacy guard: never touch the network without explicit consent.
        if (!consentConfirmed)
        {
            return new ReviewSubmissionOutcome(false, ErrorMessage: "Explicit user consent is required before sending annotations.");
        }

        var normalized = originalHash?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IsValidSha256Hex(normalized))
        {
            return new ReviewSubmissionOutcome(false, ErrorMessage: "Invalid pre-anonymization SHA-256 hash.");
        }

        try
        {
            var check = await CheckImageKnownAsync(normalized, cancellationToken).ConfigureAwait(false);
            if (!check.Known && (anonymizedPngBytes is null || anonymizedPngBytes.Length == 0))
            {
                return new ReviewSubmissionOutcome(
                    Success: false,
                    NeedsAnonymizedImage: true,
                    ErrorMessage: "This radiograph is not yet stored. Please supply the anonymized PNG image before submitting.");
            }

            using var form = new MultipartFormDataContent();
            var metadataJson = JsonSerializer.Serialize(new
            {
                originalHash = normalized,
                imageWidth = record.ImageWidth,
                imageHeight = record.ImageHeight,
                consentConfirmed = true,
                modelVersion,
                clientVersion,
                clientId,
                originalResults = record.OriginalResults,
                results = record.Results,
            }, JsonOptions);

            // Explicitly quote Content-Disposition name/filename per RFC 7578 so Cloudflare Workers'
            // request.formData() parser accepts the multipart/form-data payload (System.Net omits quotes on tokens).
            var metaContent = new StringContent(metadataJson, Encoding.UTF8);
            metaContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            {
                Name = "\"metadata\"",
            };
            form.Add(metaContent);

            // Upload the anonymized PNG ONLY when the radiograph is not already known on the server.
            if (!check.Known && anonymizedPngBytes is { Length: > 0 })
            {
                var imageContent = new ByteArrayContent(anonymizedPngBytes);
                imageContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                imageContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                {
                    Name = "\"image\"",
                    FileName = "\"anonymized.png\"",
                };
                form.Add(imageContent);
            }

            Debug.WriteLine($"[DentalAI.Review] POST {_baseUrl}/api/submissions (known={check.Known}, pngBytes={anonymizedPngBytes?.Length ?? 0}, metaChars={metadataJson.Length})");
            using var response = await _httpClient.PostAsync($"{_baseUrl}/api/submissions", form, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                var conflictDetail = await ReadServerErrorAsync(response, cancellationToken).ConfigureAwait(false);
                Debug.WriteLine($"[DentalAI.Review] HTTP 409: {conflictDetail}");
                return new ReviewSubmissionOutcome(
                    Success: false,
                    NeedsAnonymizedImage: true,
                    ErrorMessage: conflictDetail ?? "Server requires the anonymized PNG image for this radiograph.");
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorDetail = await ReadServerErrorAsync(response, cancellationToken).ConfigureAwait(false);
                var message = string.IsNullOrWhiteSpace(errorDetail)
                    ? $"Review server returned HTTP {(int)response.StatusCode}."
                    : $"Review server returned HTTP {(int)response.StatusCode}: {errorDetail}";
                Debug.WriteLine($"[DentalAI.Review] {message}");
                return new ReviewSubmissionOutcome(
                    Success: false,
                    ErrorMessage: message);
            }

            var body = await response.Content.ReadFromJsonAsync<ServerSubmitResponse>(JsonOptions, cancellationToken).ConfigureAwait(false);
            return new ReviewSubmissionOutcome(
                Success: true,
                StoredNewImage: body?.StoredNewImage ?? false,
                SubmissionId: body?.SubmissionId,
                ImageId: body?.ImageId,
                ReplacedExisting: body?.ReplacedExisting ?? false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(AnnotationReviewSubmissionService), "submit_review", ex);
            return new ReviewSubmissionOutcome(false, ErrorMessage: ex.Message);
        }
    }

    private static async Task<string?> ReadServerErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body)) return null;
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
            {
                return errProp.GetString();
            }
            return body.Length > 200 ? body[..200] : body;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(AnnotationReviewSubmissionService), "read_server_error", ex);
            return null;
        }
    }

    private static bool IsValidSha256Hex(string value)
    {
        if (value.Length != 64) return false;
        foreach (var ch in value)
        {
            bool isHex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f');
            if (!isHex) return false;
        }
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
        GC.SuppressFinalize(this);
    }

    private sealed record ServerSubmitResponse(string? SubmissionId, string? ImageId, bool StoredNewImage, bool ReplacedExisting, string? Status);
}
