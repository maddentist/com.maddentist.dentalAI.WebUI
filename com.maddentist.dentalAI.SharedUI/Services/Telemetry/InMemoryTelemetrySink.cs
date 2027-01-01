namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Thread-safe, bounded ring-buffer implementation of <see cref="ITelemetrySink"/> that stays
/// 100% local and offline by default. Optionally notifies an external forwarding delegate so
/// future opt-in telemetry backends (e.g., Sentry, OpenTelemetry, or a private Worker endpoint)
/// can be plugged in without modifying any call site.
/// </summary>
public sealed class InMemoryTelemetrySink : ITelemetrySink
{
    /// <summary>Default maximum number of recent entries retained in RAM.</summary>
    public const int DefaultCapacity = 200;

    private readonly object _lock = new();
    private readonly int _capacity;
    private readonly Queue<TelemetryEntry> _buffer;
    private readonly Action<TelemetryEntry>? _onRecord;

    /// <summary>
    /// Initializes a new bounded in-memory telemetry sink.
    /// </summary>
    /// <param name="capacity">Maximum number of entries to keep (must be at least 1).</param>
    /// <param name="onRecord">Optional callback invoked after storing each entry (e.g., future opt-in exporter).</param>
    public InMemoryTelemetrySink(int capacity = DefaultCapacity, Action<TelemetryEntry>? onRecord = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
        _buffer = new Queue<TelemetryEntry>(capacity);
        _onRecord = onRecord;
    }

    /// <inheritdoc />
    public void Record(TelemetryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_lock)
        {
            while (_buffer.Count >= _capacity)
            {
                _buffer.Dequeue();
            }

            _buffer.Enqueue(entry);
        }

        _onRecord?.Invoke(entry);
    }

    /// <inheritdoc />
    public IReadOnlyList<TelemetryEntry> GetRecentEntries()
    {
        lock (_lock)
        {
            return [.. _buffer];
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_lock)
        {
            _buffer.Clear();
        }
    }
}
