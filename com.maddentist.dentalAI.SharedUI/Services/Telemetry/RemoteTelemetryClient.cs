using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Generated;
using Microsoft.Extensions.Logging;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Wire payload for a single sanitized telemetry event sent to <c>dentalai-telemetry</c>.
/// Contains strictly zero PHI, zero radiographs, zero emails, and zero persistent device IDs.
/// </summary>
public sealed record RemoteTelemetryEvent(
    string SessionId,
    string EventType,
    string? Level,
    string EventName,
    string? Category,
    string? Message,
    string? ExceptionType,
    string? AppVersion,
    string Host,
    string OsFamily,
    long? DurationMs = null,
    IReadOnlyDictionary<string, string>? Properties = null);

/// <summary>Batch wrapper posted to <c>POST /api/events</c>.</summary>
/// <param name="Events">Collection of 1..25 sanitized events.</param>
public sealed record RemoteTelemetryBatch(IReadOnlyList<RemoteTelemetryEvent> Events);

/// <summary>
/// Opt-in client for DentalAI's private anonymous telemetry Cloudflare Worker.
/// Guarantees zero outbound network traffic whenever <see cref="IsEnabled"/> is <c>false</c>.
/// </summary>
public interface IRemoteTelemetryClient
{
    /// <summary>Gets whether the user has explicitly opted in to anonymous remote telemetry.</summary>
    bool IsEnabled { get; }

    /// <summary>Updates the active opt-in consent state. Disabling clears any queued unsent events.</summary>
    /// <param name="enabled"><c>true</c> to allow sanitized batch uploads; <c>false</c> to drop queued events.</param>
    void SetEnabled(bool enabled);

    /// <summary>Enqueues a diagnostic <see cref="TelemetryEntry"/> (only <c>Warning+</c> are forwarded remotely).</summary>
    /// <param name="entry">Log record emitted by <see cref="DentalTelemetryLoggerProvider"/>.</param>
    void EnqueueLog(TelemetryEntry entry);

    /// <summary>Records an anonymous usage milestone (e.g., <c>inference_completed</c>).</summary>
    /// <param name="eventName">Stable snake_case event identifier.</param>
    /// <param name="durationMs">Optional elapsed duration in milliseconds.</param>
    /// <param name="properties">Optional sanitized non-PHI scalar metadata.</param>
    void RecordUsageEvent(string eventName, long? durationMs = null, IReadOnlyDictionary<string, string>? properties = null);

    /// <summary>Flushes queued events in bounded batches when opted in. Never throws on network failure.</summary>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Number of events accepted by the server (0 when disabled or offline).</returns>
    Task<int> FlushAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Explicitly sends a single user-authored comment to the telemetry Worker as a <c>comment</c> event.
    /// Allowed even when automated telemetry is disabled because it requires an explicit user click.
    /// Never throws on network failure.
    /// </summary>
    /// <param name="message">Comment text (trimmed and capped at 2000 characters).</param>
    /// <param name="category">Short feedback category (e.g. <c>general</c>, <c>bug</c>, <c>feature</c>, <c>accuracy</c>).</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns><c>true</c> if the server accepted the comment; otherwise <c>false</c>.</returns>
    Task<bool> SendCommentAsync(string message, string category = "general", CancellationToken cancellationToken = default);
}

/// <summary>
/// Default HTTP batching implementation of <see cref="IRemoteTelemetryClient"/>.
/// Generates a fresh ephemeral session GUID per app run and never persists device identifiers.
/// </summary>
public sealed class RemoteTelemetryClient : IRemoteTelemetryClient, IDisposable
{
    /// <summary>Default production endpoint of the DentalAI Anonymous Telemetry Worker.</summary>
    public const string DefaultEndpointUrl = "https://dentalai-telemetry.maddentist.workers.dev";

    /// <summary>Maximum events per HTTP batch request (matches Worker limit).</summary>
    public const int MaxBatchSize = 25;

    /// <summary>Maximum length of a user-submitted comment message (matches Worker limit).</summary>
    public const int MaxCommentLength = 2000;

    private static readonly HashSet<string> AllowedCommentCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "general",
        "bug",
        "feature",
        "accuracy"
    };

    private const int MaxQueueSize = 50;
    private const int AutoFlushThreshold = 5;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly object _queueLock = new();
    private readonly Queue<RemoteTelemetryEvent> _queue = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly string _ingestUrl;
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly string _host;
    private readonly string _osFamily;
    private readonly string _appVersion;
    private volatile bool _isEnabled;
    private bool _disposed;

    /// <summary>
    /// Initializes a new opt-in telemetry client (disabled by default until <see cref="SetEnabled"/> is called).
    /// </summary>
    /// <param name="host">Host identifier (<c>"webui"</c> or <c>"winui"</c>).</param>
    /// <param name="httpClient">Optional injected <see cref="HttpClient"/> for testing.</param>
    /// <param name="endpointBaseUrl">Optional base URL override for the telemetry Worker.</param>
    public RemoteTelemetryClient(
        string host,
        HttpClient? httpClient = null,
        string? endpointBaseUrl = null)
    {
        _host = string.Equals(host, "webui", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "winui", StringComparison.OrdinalIgnoreCase)
            ? host.ToLowerInvariant()
            : "unknown";
        _osFamily = DetectOsFamily(_host);
        _appVersion = AppReleaseManifest.CurrentVersion.FullVersion;

        var baseUrl = string.IsNullOrWhiteSpace(endpointBaseUrl)
            ? DefaultEndpointUrl
            : endpointBaseUrl.Trim().TrimEnd('/');
        _ingestUrl = $"{baseUrl}/api/events";

        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            _ownsClient = true;
        }
        else
        {
            _httpClient = httpClient;
        }
    }

    /// <inheritdoc />
    public bool IsEnabled => _isEnabled;

    /// <inheritdoc />
    public void SetEnabled(bool enabled)
    {
        _isEnabled = enabled;
        if (!enabled)
        {
            lock (_queueLock)
            {
                _queue.Clear();
            }
        }
    }

    /// <inheritdoc />
    public void EnqueueLog(TelemetryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!_isEnabled || _disposed || entry.Level < LogLevel.Warning)
        {
            return;
        }

        Enqueue(new RemoteTelemetryEvent(
            SessionId: _sessionId,
            EventType: "log",
            Level: entry.Level.ToString(),
            EventName: entry.EventId > 0 ? $"event_{entry.EventId}" : entry.Level.ToString(),
            Category: entry.Category,
            Message: entry.Message,
            ExceptionType: entry.ExceptionType,
            AppVersion: _appVersion,
            Host: _host,
            OsFamily: _osFamily,
            Properties: entry.Properties));

        if (entry.Level >= LogLevel.Error)
        {
            // Flush errors and critical crashes immediately rather than waiting for the 5-event batch threshold.
            _ = Task.Run(() => FlushAsync());
        }
    }

    /// <inheritdoc />
    public void RecordUsageEvent(string eventName, long? durationMs = null, IReadOnlyDictionary<string, string>? properties = null)
    {
        if (!_isEnabled || _disposed || string.IsNullOrWhiteSpace(eventName))
        {
            return;
        }

        Enqueue(new RemoteTelemetryEvent(
            SessionId: _sessionId,
            EventType: "usage",
            Level: nameof(LogLevel.Information),
            EventName: eventName.Trim(),
            Category: "usage",
            Message: null,
            ExceptionType: null,
            AppVersion: _appVersion,
            Host: _host,
            OsFamily: _osFamily,
            DurationMs: durationMs,
            Properties: properties));
    }

    /// <inheritdoc />
    public async Task<int> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (!_isEnabled || _disposed)
        {
            return 0;
        }

        if (!await _flushLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        var totalSent = 0;
        try
        {
            while (_isEnabled && !_disposed)
            {
                List<RemoteTelemetryEvent> batch;
                lock (_queueLock)
                {
                    if (_queue.Count == 0)
                    {
                        break;
                    }

                    batch = new List<RemoteTelemetryEvent>(Math.Min(MaxBatchSize, _queue.Count));
                    while (batch.Count < MaxBatchSize && _queue.Count > 0)
                    {
                        batch.Add(_queue.Dequeue());
                    }
                }

                using var response = await _httpClient
                    .PostAsJsonAsync(_ingestUrl, new RemoteTelemetryBatch(batch), JsonOptions, cancellationToken)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    break;
                }

                totalSent += batch.Count;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            // Never disrupt an offline clinical session when telemetry upload fails.
        }
        finally
        {
            _flushLock.Release();
        }

        return totalSent;
    }

    /// <inheritdoc />
    public async Task<bool> SendCommentAsync(
        string message,
        string category = "general",
        CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var trimmedMessage = message.Trim();
        if (trimmedMessage.Length > MaxCommentLength)
        {
            trimmedMessage = trimmedMessage[..MaxCommentLength];
        }

        var normalizedCategory = AllowedCommentCategories.Contains(category?.Trim() ?? string.Empty)
            ? category!.Trim().ToLowerInvariant()
            : "general";

        var commentEvent = new RemoteTelemetryEvent(
            SessionId: _sessionId,
            EventType: "comment",
            Level: nameof(LogLevel.Information),
            EventName: "user_comment",
            Category: normalizedCategory,
            Message: trimmedMessage,
            ExceptionType: null,
            AppVersion: _appVersion,
            Host: _host,
            OsFamily: _osFamily);

        try
        {
            using var response = await _httpClient
                .PostAsJsonAsync(_ingestUrl, new RemoteTelemetryBatch([commentEvent]), JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            // Never crash an offline clinical session when submitting optional feedback.
            return false;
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
        _flushLock.Dispose();
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private void Enqueue(RemoteTelemetryEvent telemetryEvent)
    {
        var shouldFlush = false;
        lock (_queueLock)
        {
            while (_queue.Count >= MaxQueueSize)
            {
                _queue.Dequeue();
            }

            _queue.Enqueue(telemetryEvent);
            shouldFlush = _queue.Count >= AutoFlushThreshold;
        }

        if (shouldFlush)
        {
            _ = Task.Run(() => FlushAsync());
        }
    }

    private static string DetectOsFamily(string host)
    {
        if (string.Equals(host, "webui", StringComparison.OrdinalIgnoreCase))
        {
            return "browser";
        }

        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "macos";
        if (OperatingSystem.IsLinux()) return "linux";
        return RuntimeInformation.OSDescription.Contains("Windows", StringComparison.OrdinalIgnoreCase)
            ? "windows"
            : "unknown";
    }
}
