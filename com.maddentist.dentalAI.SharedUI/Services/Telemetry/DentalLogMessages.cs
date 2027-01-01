using Microsoft.Extensions.Logging;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Source-generated high-performance <see cref="LoggerMessageAttribute"/> delegates for DentalAI.
/// Guarantees zero-allocation structured logging and zero <c>CA1848</c> Roslyn warnings.
/// </summary>
internal static partial class DentalLogMessages
{
    /// <summary>Logs an unexpected workspace operation failure in <c>Home</c>.</summary>
    [LoggerMessage(EventId = 1001, Level = LogLevel.Error, Message = "Operation failed in workspace: {Message}")]
    public static partial void WorkspaceOperationFailed(ILogger logger, Exception exception, string message);

    /// <summary>Logs that offline Tesseract.js OCR was unavailable during PHI scanning.</summary>
    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning, Message = "Offline PHI OCR unavailable: {OcrError}")]
    public static partial void OfflinePhiOcrUnavailable(ILogger logger, string ocrError);

    /// <summary>Logs a failure registering browser fullscreen DOM event listeners.</summary>
    [LoggerMessage(EventId = 2001, Level = LogLevel.Warning, Message = "Fullscreen listener setup failed.")]
    public static partial void FullscreenListenerSetupFailed(ILogger logger, Exception exception);

    /// <summary>Logs a failure toggling browser fullscreen mode.</summary>
    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning, Message = "Fullscreen toggle failed.")]
    public static partial void FullscreenToggleFailed(ILogger logger, Exception exception);
}
