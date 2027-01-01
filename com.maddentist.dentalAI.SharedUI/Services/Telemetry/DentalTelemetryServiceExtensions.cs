using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Dependency-injection and logging registration helpers for DentalAI's centralized
/// offline-first logging and pluggable telemetry pipeline.
/// </summary>
public static class DentalTelemetryServiceExtensions
{
    /// <summary>
    /// Registers the shared <see cref="ITelemetrySink"/> (bounded in-memory ring buffer by default),
    /// an opt-in <see cref="IRemoteTelemetryClient"/> (disabled by default until explicit user consent),
    /// and attaches <see cref="DentalTelemetryLoggerProvider"/> to the host <see cref="ILoggingBuilder"/>.
    /// </summary>
    /// <param name="services">Application service collection.</param>
    /// <param name="logging">Host logging builder.</param>
    /// <param name="host">Host identifier (<c>"webui"</c> or <c>"winui"</c>).</param>
    /// <param name="capacity">Maximum number of entries retained in the in-memory buffer.</param>
    /// <param name="appMinimumLevel">Minimum level captured for <c>com.maddentist.dentalAI.*</c> categories.</param>
    /// <returns>The created <see cref="ITelemetrySink"/> instance registered as a singleton.</returns>
    public static ITelemetrySink AddDentalTelemetry(
        this IServiceCollection services,
        ILoggingBuilder logging,
        string host = "unknown",
        int capacity = InMemoryTelemetrySink.DefaultCapacity,
        LogLevel appMinimumLevel = LogLevel.Information)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(logging);

        var remoteClient = new RemoteTelemetryClient(host);
        var sink = new InMemoryTelemetrySink(capacity, remoteClient.EnqueueLog);
        DentalExceptionTelemetry.Configure(sink);
        services.AddSingleton<IRemoteTelemetryClient>(remoteClient);
        services.AddSingleton<ITelemetrySink>(sink);
        // Register as ILoggerProvider directly so SharedUI needs zero extra NuGet packages beyond Logging.Abstractions.
        services.AddSingleton<ILoggerProvider>(new DentalTelemetryLoggerProvider(sink, appMinimumLevel));
        return sink;
    }
}
