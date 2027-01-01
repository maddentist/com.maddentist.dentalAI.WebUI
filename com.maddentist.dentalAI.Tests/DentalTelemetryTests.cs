using System.Net;
using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.Extensions.Logging;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for DentalAI's centralized offline-first logging and opt-in remote telemetry pipeline.
/// </summary>
public sealed class DentalTelemetryTests
{
    private sealed class RecordingHandler(HttpStatusCode statusCode = HttpStatusCode.Accepted) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public int CallCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            if (request.Content is not null)
            {
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            return new HttpResponseMessage(statusCode);
        }
    }

    private sealed class MemorySettingsService : IAppSettingsService
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void InMemoryTelemetrySink_EnforcesBoundedCapacityAndClears()
    {
        var sink = new InMemoryTelemetrySink(capacity: 2);

        sink.Record(new TelemetryEntry(DateTimeOffset.UtcNow, LogLevel.Information, "Cat", 1, "first"));
        sink.Record(new TelemetryEntry(DateTimeOffset.UtcNow, LogLevel.Information, "Cat", 2, "second"));
        sink.Record(new TelemetryEntry(DateTimeOffset.UtcNow, LogLevel.Warning, "Cat", 3, "third"));

        var entries = sink.GetRecentEntries();
        Assert.Equal(2, entries.Count);
        Assert.Equal("second", entries[0].Message);
        Assert.Equal("third", entries[1].Message);

        sink.Clear();
        Assert.Empty(sink.GetRecentEntries());
    }

    [Fact]
    public void InMemoryTelemetrySink_ForwardsEntriesToOptionalCallback()
    {
        TelemetryEntry? forwarded = null;
        var sink = new InMemoryTelemetrySink(capacity: 10, onRecord: e => forwarded = e);

        sink.Record(new TelemetryEntry(DateTimeOffset.UtcNow, LogLevel.Error, "Cat", 42, "boom", nameof(InvalidOperationException)));

        Assert.NotNull(forwarded);
        Assert.Equal(42, forwarded.EventId);
        Assert.Equal(nameof(InvalidOperationException), forwarded.ExceptionType);
    }

    [Fact]
    public void DentalTelemetryLoggerProvider_FiltersFrameworkInfoAndCapturesAppLogs()
    {
        var sink = new InMemoryTelemetrySink(capacity: 16);
        using var provider = new DentalTelemetryLoggerProvider(sink, appMinimumLevel: LogLevel.Information);

        var appLogger = provider.CreateLogger("com.maddentist.dentalAI.SharedUI.Pages.Home");
        var frameworkLogger = provider.CreateLogger("Microsoft.AspNetCore.Hosting");

        appLogger.Log(LogLevel.Debug, new EventId(1), "Should be skipped", null, static (s, _) => s);
        appLogger.Log(LogLevel.Information, new EventId(2), "App info captured", null, static (s, _) => s);
        frameworkLogger.Log(LogLevel.Information, new EventId(3), "Framework info skipped", null, static (s, _) => s);
        frameworkLogger.Log(LogLevel.Warning, new EventId(4), "Framework warning captured", null, static (s, _) => s);
        appLogger.Log(
            LogLevel.Error,
            new EventId(5),
            "App error",
            new InvalidOperationException("sensitive details"),
            static (s, _) => s);

        var entries = sink.GetRecentEntries();
        Assert.Equal(3, entries.Count);
        Assert.Equal("App info captured", entries[0].Message);
        Assert.Equal(2, entries[0].EventId);
        Assert.Equal("Framework warning captured", entries[1].Message);
        Assert.Equal(LogLevel.Error, entries[2].Level);
        Assert.Equal(nameof(InvalidOperationException), entries[2].ExceptionType);
    }

    [Fact]
    public void DentalLogMessages_RecordStructuredEventsThroughProvider()
    {
        var sink = new InMemoryTelemetrySink(capacity: 8);
        using var provider = new DentalTelemetryLoggerProvider(sink, appMinimumLevel: LogLevel.Information);
        var logger = provider.CreateLogger("com.maddentist.dentalAI.SharedUI.Pages.Home");

        DentalLogMessages.OfflinePhiOcrUnavailable(logger, "wasm_init_failed");
        DentalLogMessages.WorkspaceOperationFailed(logger, new IOException("disk full"), "disk full");

        var entries = sink.GetRecentEntries();
        Assert.Equal(2, entries.Count);
        Assert.Equal(1002, entries[0].EventId);
        Assert.Contains("wasm_init_failed", entries[0].Message, StringComparison.Ordinal);
        Assert.Equal(1001, entries[1].EventId);
        Assert.Equal(nameof(IOException), entries[1].ExceptionType);
    }

    [Fact]
    public async Task TelemetryPreferences_DefaultsToFalseAndPersistsOptIn()
    {
        var settings = new MemorySettingsService();
        Assert.False(await TelemetryPreferences.IsEnabledAsync(settings));

        await TelemetryPreferences.SaveEnabledAsync(settings, true);
        Assert.True(await TelemetryPreferences.IsEnabledAsync(settings));

        await TelemetryPreferences.SaveEnabledAsync(settings, false);
        Assert.False(await TelemetryPreferences.IsEnabledAsync(settings));
    }

    [Fact]
    public async Task RemoteTelemetryClient_NeverTransmitsWhenDisabled()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        using var client = new RemoteTelemetryClient("winui", http, "https://telemetry.example.invalid");

        client.RecordUsageEvent("inference_completed", durationMs: 420);
        client.EnqueueLog(new TelemetryEntry(DateTimeOffset.UtcNow, LogLevel.Error, "Cat", 1001, "boom", nameof(IOException)));

        var sent = await client.FlushAsync();
        Assert.Equal(0, sent);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task RemoteTelemetryClient_BatchesOnlyWarningLogsAndUsageWhenEnabled()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        using var client = new RemoteTelemetryClient("webui", http, "https://telemetry.example.invalid");
        client.SetEnabled(true);

        client.EnqueueLog(new TelemetryEntry(DateTimeOffset.UtcNow, LogLevel.Information, "Cat", 1, "ignored info"));
        client.EnqueueLog(new TelemetryEntry(DateTimeOffset.UtcNow, LogLevel.Warning, "Cat", 1002, "ocr unavailable"));
        client.RecordUsageEvent("inference_completed", durationMs: 850, new Dictionary<string, string> { ["teeth_present"] = "28" });

        var sent = await client.FlushAsync();
        Assert.Equal(2, sent);
        Assert.Equal(1, handler.CallCount);

        using var doc = JsonDocument.Parse(handler.Bodies[0]);
        var events = doc.RootElement.GetProperty("events");
        Assert.Equal(2, events.GetArrayLength());
        Assert.Equal("log", events[0].GetProperty("eventType").GetString());
        Assert.Equal("usage", events[1].GetProperty("eventType").GetString());
        Assert.Equal("inference_completed", events[1].GetProperty("eventName").GetString());
        Assert.Equal("webui", events[1].GetProperty("host").GetString());
        Assert.Equal("browser", events[1].GetProperty("osFamily").GetString());
    }
}
