using Microsoft.Extensions.Logging;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Lightweight, thread-safe bridge that records caught and unhandled exceptions into the active
/// <see cref="ITelemetrySink"/> (feeding both the in-memory diagnostic ring buffer and opt-in
/// <see cref="IRemoteTelemetryClient"/>). Guarantees zero PHI by recording only the category,
/// operation tag, CLR exception type, and a length-capped diagnostic message.
/// </summary>
public static class DentalExceptionTelemetry
{
    /// <summary>Event ID for non-fatal handled warnings.</summary>
    public const int HandledWarningEventId = 1010;

    /// <summary>Event ID for handled operational errors.</summary>
    public const int HandledErrorEventId = 1011;

    /// <summary>Event ID for unhandled / unobserved exceptions.</summary>
    public const int UnhandledExceptionEventId = 1099;

    private const int MaxMessageLength = 400;

    private static volatile ITelemetrySink? _sink;
    private static int _globalHandlersRegistered;

    /// <summary>Binds the active <see cref="ITelemetrySink"/> used by static recording calls.</summary>
    /// <param name="sink">Configured sink instance, or <c>null</c> to detach (e.g. in tests).</param>
    public static void Configure(ITelemetrySink? sink) => _sink = sink;

    /// <summary>Records a caught non-fatal exception as a <see cref="LogLevel.Warning"/> telemetry entry.</summary>
    /// <param name="category">Short logical source/component name.</param>
    /// <param name="operation">Stable operation identifier (never include patient data or full paths).</param>
    /// <param name="exception">The caught exception.</param>
    public static void RecordWarning(string category, string operation, Exception exception) =>
        Record(LogLevel.Warning, HandledWarningEventId, category, operation, exception);

    /// <summary>Records a caught operational error as a <see cref="LogLevel.Error"/> telemetry entry.</summary>
    /// <param name="category">Short logical source/component name.</param>
    /// <param name="operation">Stable operation identifier (never include patient data or full paths).</param>
    /// <param name="exception">The caught exception.</param>
    public static void RecordError(string category, string operation, Exception exception) =>
        Record(LogLevel.Error, HandledErrorEventId, category, operation, exception);

    /// <summary>Records an unhandled or unobserved exception as <see cref="LogLevel.Critical"/>.</summary>
    /// <param name="source">Origin hook name (e.g. <c>AppDomain.UnhandledException</c>).</param>
    /// <param name="exception">The unhandled exception.</param>
    public static void RecordUnhandled(string source, Exception exception) =>
        Record(LogLevel.Critical, UnhandledExceptionEventId, "Global", source, exception);

    /// <summary>
    /// Registers process-wide handlers for <see cref="AppDomain.UnhandledException"/> and
    /// <see cref="TaskScheduler.UnobservedTaskException"/> once per process.
    /// </summary>
    public static void RegisterGlobalHandlers()
    {
        if (Interlocked.Exchange(ref _globalHandlersRegistered, 1) != 0)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                RecordUnhandled("AppDomain.UnhandledException", ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            RecordUnhandled("TaskScheduler.UnobservedTaskException", args.Exception);
        };
    }

    private static void Record(
        LogLevel level,
        int eventId,
        string category,
        string operation,
        Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var sink = _sink;
        if (sink is null)
        {
            return;
        }

        var rawDetail = string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : exception.Message.Trim();
        var message = $"{operation}: {rawDetail}";
        if (message.Length > MaxMessageLength)
        {
            message = message[..MaxMessageLength];
        }

        sink.Record(new TelemetryEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            Level: level,
            Category: string.IsNullOrWhiteSpace(category) ? "DentalAI" : category,
            EventId: eventId,
            Message: message,
            ExceptionType: exception.GetType().Name));
    }
}
