using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// <see cref="ILoggerProvider"/> that bridges <see cref="ILogger"/> calls across DentalAI into
/// the centralized <see cref="ITelemetrySink"/>. Captures <see cref="LogLevel.Information"/> and above
/// for <c>com.maddentist.dentalAI.*</c> categories and <see cref="LogLevel.Warning"/> and above for
/// all other framework categories to keep the ring buffer focused and low-noise.
/// </summary>
/// <param name="sink">Target telemetry sink receiving sanitized entries.</param>
/// <param name="appMinimumLevel">Minimum level recorded for DentalAI categories.</param>
public sealed class DentalTelemetryLoggerProvider(
    ITelemetrySink sink,
    LogLevel appMinimumLevel = LogLevel.Information) : ILoggerProvider
{
    private const string AppCategoryPrefix = "com.maddentist.dentalAI";

    private readonly ITelemetrySink _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    private readonly ConcurrentDictionary<string, DentalTelemetryLogger> _loggers = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new DentalTelemetryLogger(name, _sink, appMinimumLevel));

    /// <inheritdoc />
    public void Dispose() => _loggers.Clear();

    /// <summary>Per-category logger forwarding filtered entries into <see cref="ITelemetrySink"/>.</summary>
    private sealed class DentalTelemetryLogger(
        string categoryName,
        ITelemetrySink sink,
        LogLevel appMinimumLevel) : ILogger
    {
        private readonly bool _isAppCategory =
            categoryName.StartsWith(AppCategoryPrefix, StringComparison.Ordinal);

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel)
        {
            if (logLevel == LogLevel.None)
            {
                return false;
            }

            var minLevel = _isAppCategory ? appMinimumLevel : LogLevel.Warning;
            return logLevel >= minLevel;
        }

        /// <inheritdoc />
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(formatter);
            var message = formatter(state, exception);

            sink.Record(new TelemetryEntry(
                TimestampUtc: DateTimeOffset.UtcNow,
                Level: logLevel,
                Category: categoryName,
                EventId: eventId.Id,
                Message: message,
                ExceptionType: exception?.GetType().Name));
        }
    }
}
