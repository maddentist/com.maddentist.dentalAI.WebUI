using Microsoft.Extensions.Logging;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Immutable, privacy-safe log or telemetry record captured by DentalAI's centralized
/// logging pipeline. Implementations must never store radiograph bytes, unredacted file paths,
/// or patient-identifiable information (PHI) in <see cref="Message"/> or <see cref="Properties"/>.
/// </summary>
/// <param name="TimestampUtc">UTC timestamp when the event was recorded.</param>
/// <param name="Level">Severity level from <see cref="LogLevel"/>.</param>
/// <param name="Category">Logger category (typically the full type name).</param>
/// <param name="EventId">Optional structured <see cref="EventId"/> numeric identifier.</param>
/// <param name="Message">Formatted diagnostic message.</param>
/// <param name="ExceptionType">Short CLR exception type name when an exception was attached.</param>
/// <param name="Properties">Optional sanitized scalar metadata key/value pairs.</param>
public sealed record TelemetryEntry(
    DateTimeOffset TimestampUtc,
    LogLevel Level,
    string Category,
    int EventId,
    string Message,
    string? ExceptionType = null,
    IReadOnlyDictionary<string, string>? Properties = null);

/// <summary>
/// Pluggable sink for DentalAI diagnostic logs and future opt-in telemetry forwarding.
/// By default, DentalAI uses <see cref="InMemoryTelemetrySink"/> (100% offline, zero network calls).
/// </summary>
public interface ITelemetrySink
{
    /// <summary>Records a single sanitized telemetry entry.</summary>
    /// <param name="entry">Entry to append.</param>
    void Record(TelemetryEntry entry);

    /// <summary>Returns a snapshot of recently recorded entries in chronological order.</summary>
    /// <returns>Immutable copy of buffered entries.</returns>
    IReadOnlyList<TelemetryEntry> GetRecentEntries();

    /// <summary>Clears all buffered entries from memory.</summary>
    void Clear();
}
