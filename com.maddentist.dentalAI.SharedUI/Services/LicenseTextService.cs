using System.Collections.Concurrent;
using com.maddentist.dentalAI.SharedUI.Helpers;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Default <see cref="ILicenseTextService"/> implementation that fetches verbatim SPDX license text
/// over HTTP with a bounded timeout and caches successful responses in memory for the current session.
/// </summary>
public sealed class LicenseTextService : ILicenseTextService, IDisposable
{
    /// <summary>Maximum time to wait for an external raw license text response before falling back offline.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>HTTP client used to download raw plain-text license files.</summary>
    private readonly HttpClient _httpClient;

    /// <summary>Indicates whether this instance owns and should dispose <see cref="_httpClient"/>.</summary>
    private readonly bool _ownsHttpClient;

    /// <summary>Session-level in-memory cache keyed by SPDX identifier to avoid redundant network fetches.</summary>
    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new <see cref="LicenseTextService"/> with a self-managed <see cref="HttpClient"/>.
    /// Used on hosts such as WinUI where no shared <see cref="HttpClient"/> is pre-registered in DI.
    /// </summary>
    public LicenseTextService()
        : this(new HttpClient(), ownsHttpClient: true)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="LicenseTextService"/> using an externally supplied <see cref="HttpClient"/>
    /// (for Blazor WebAssembly DI or unit testing with a mock <see cref="HttpMessageHandler"/>).
    /// </summary>
    /// <param name="httpClient">HTTP client used for outbound license text requests.</param>
    public LicenseTextService(HttpClient httpClient)
        : this(httpClient, ownsHttpClient: false)
    {
    }

    /// <summary>Internal constructor capturing ownership semantics for <see cref="Dispose"/>.</summary>
    /// <param name="httpClient">HTTP client instance.</param>
    /// <param name="ownsHttpClient"><c>true</c> if <see cref="Dispose"/> should dispose <paramref name="httpClient"/>.</param>
    private LicenseTextService(HttpClient httpClient, bool ownsHttpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _ownsHttpClient = ownsHttpClient;
    }

    /// <inheritdoc />
    public async Task<string?> GetLicenseTextAsync(
        LicenseDefinition license,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(license);

        // Return immediately if this SPDX license text was already fetched during the session.
        if (_cache.TryGetValue(license.SpdxId, out var cached))
        {
            return cached;
        }

        if (string.IsNullOrWhiteSpace(license.RawTextUrl))
        {
            return null;
        }

        // Enforce a bounded timeout while honoring caller cancellation (e.g. closing the dialog).
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        try
        {
            using var response = await _httpClient.GetAsync(license.RawTextUrl, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var text = (await response.Content.ReadAsStringAsync(timeoutCts.Token)).Trim();
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            // Cache non-empty license text so reopening the same license pill is instantaneous.
            _cache[license.SpdxId] = text;
            return text;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Propagate explicit caller cancellation without treating it as a network error.
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(LicenseTextService), "fetch_license_text", ex);
            // Offline, CORS-blocked, or timed out — caller displays the localized fallback summary & official link.
            return null;
        }
    }

    /// <summary>Disposes the owned <see cref="HttpClient"/> when created via the parameterless constructor.</summary>
    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
