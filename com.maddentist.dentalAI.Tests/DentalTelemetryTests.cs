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

    [Fact]
    public async Task RemoteTelemetryClient_SendCommentAsync_PostsEvenWhenAutoTelemetryIsOff()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        using var client = new RemoteTelemetryClient("winui", http, "https://telemetry.example.invalid");

        // Automated telemetry remains disabled (default off).
        var sent = await client.SendCommentAsync("  Great tool, minor lag on zoom.  ", "feature");

        Assert.True(sent);
        Assert.Equal(1, handler.CallCount);

        using var doc = JsonDocument.Parse(handler.Bodies[0]);
        var ev = doc.RootElement.GetProperty("events")[0];
        Assert.Equal("comment", ev.GetProperty("eventType").GetString());
        Assert.Equal("user_comment", ev.GetProperty("eventName").GetString());
        Assert.Equal("feature", ev.GetProperty("category").GetString());
        Assert.Equal("Great tool, minor lag on zoom.", ev.GetProperty("message").GetString());
        Assert.Equal("winui", ev.GetProperty("host").GetString());
    }

    [Fact]
    public async Task RemoteTelemetryClient_SendCommentAsync_RejectsWhitespaceAndNormalizesCategory()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        using var client = new RemoteTelemetryClient("webui", http, "https://telemetry.example.invalid");

        Assert.False(await client.SendCommentAsync("   ", "bug"));
        Assert.Equal(0, handler.CallCount);

        Assert.True(await client.SendCommentAsync("Hello", "unknown-cat"));
        using var doc = JsonDocument.Parse(handler.Bodies[0]);
        Assert.Equal("general", doc.RootElement.GetProperty("events")[0].GetProperty("category").GetString());
    }

    [Fact]
    public void DentalExceptionTelemetry_RecordsWarningErrorAndUnhandledIntoSink()
    {
        var sink = new InMemoryTelemetrySink(capacity: 10);
        DentalExceptionTelemetry.Configure(sink);
        try
        {
            DentalExceptionTelemetry.RecordWarning("TestSvc", "op_warn", new IOException("temp failure"));
            DentalExceptionTelemetry.RecordError("TestSvc", "op_err", new InvalidOperationException("bad state"));
            DentalExceptionTelemetry.RecordUnhandled("AppDomain", new TimeoutException("boom"));

            var entries = sink.GetRecentEntries();
            Assert.Equal(3, entries.Count);
            Assert.Equal(LogLevel.Warning, entries[0].Level);
            Assert.Equal(DentalExceptionTelemetry.HandledWarningEventId, entries[0].EventId);
            Assert.Equal(nameof(IOException), entries[0].ExceptionType);
            Assert.Equal(LogLevel.Error, entries[1].Level);
            Assert.Equal(DentalExceptionTelemetry.HandledErrorEventId, entries[1].EventId);
            Assert.Equal(LogLevel.Critical, entries[2].Level);
            Assert.Equal(DentalExceptionTelemetry.UnhandledExceptionEventId, entries[2].EventId);
        }
        finally
        {
            DentalExceptionTelemetry.Configure(null);
        }
    }

    [Fact]
    public void InferenceTelemetryBuilder_IncludesHardwareModelAndEnforcesWorkerCaps()
    {
        var props = InferenceTelemetryBuilder.BuildProperties(
            appVariant: "WINUI",
            aiModelVersion: 15,
            pipelineMode: "two_stage_crop",
            teethPresent: 28,
            imageWidth: 2400,
            imageHeight: 1200,
            hardware: new HardwareDiagnosticsSnapshot
            {
                CpuCores = 16,
                RamGb = 16,
                SupportsWebGpu = true,
                SupportsWasmSimd = true,
                GpuVendor = "Google Inc. (NVIDIA)",
                GpuRenderer = new string('G', 120),
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/134.0.0.0 Edg/134.0.1.2",
                Platform = "Windows",
                OsVersion = "15.0.0",
                Architecture = "x86"
            },
            appVersion: "15.17.0224",
            osDescription: "Microsoft Windows 11",
            processArch: "x64");

        Assert.True(props.Count <= InferenceTelemetryBuilder.MaxProperties);
        Assert.Equal("winui", props["variant"]);
        Assert.Equal("15", props["ai_ver"]);
        Assert.Equal("15.17.0224", props["app_ver"]);
        Assert.Equal("two_stage_crop", props["pipeline"]);
        Assert.Equal("webgpu", props["provider"]);
        Assert.Equal("16", props["cpu_cores"]);
        Assert.Equal("16", props["ram_gb"]);
        Assert.Equal("Edge/134", props["engine"]);
        Assert.Equal("2400x1200", props["image_size"]);
        Assert.Equal("x64", props["cpu_arch"]);
        Assert.Equal(InferenceTelemetryBuilder.MaxValueLength, props["gpu"].Length);
    }
}
