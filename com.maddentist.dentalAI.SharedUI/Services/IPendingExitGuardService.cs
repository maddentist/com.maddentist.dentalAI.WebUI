namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Tracks whether unsent pending review annotations exist and coordinates the exit confirmation prompt
/// across desktop (<c>AppWindow.Closing</c> on WinUI 3) and WebAssembly (<c>beforeunload</c>).
/// </summary>
public interface IPendingExitGuardService
{
    /// <summary>Gets or sets the current number of pending modified studies not yet sent for review.</summary>
    int PendingCount { get; set; }

    /// <summary>Raised when the user attempts to close the WinUI window while pending reviews remain.</summary>
    event Action? ExitPromptRequested;

    /// <summary>
    /// Determines whether an incoming window close event should be cancelled to show the warning dialog.
    /// Consumes a one-shot bypass flag when the user explicitly chooses to exit anyway.
    /// </summary>
    bool ShouldInterceptClose();

    /// <summary>Raises <see cref="ExitPromptRequested"/> so the shared UI opens the confirmation modal.</summary>
    void RequestExitPrompt();

    /// <summary>Allows the very next window close attempt to proceed without showing the warning dialog.</summary>
    void AllowNextClose();
}

/// <summary>
/// Default thread-safe in-memory implementation of <see cref="IPendingExitGuardService"/>.
/// </summary>
public sealed class PendingExitGuardService : IPendingExitGuardService
{
    private int _pendingCount;
    private int _bypassNextClose;

    /// <inheritdoc />
    public int PendingCount
    {
        get => Volatile.Read(ref _pendingCount);
        set => Volatile.Write(ref _pendingCount, Math.Max(0, value));
    }

    /// <inheritdoc />
    public event Action? ExitPromptRequested;

    /// <inheritdoc />
    public bool ShouldInterceptClose()
    {
        if (Interlocked.Exchange(ref _bypassNextClose, 0) == 1)
        {
            return false;
        }

        return PendingCount > 0;
    }

    /// <inheritdoc />
    public void RequestExitPrompt() => ExitPromptRequested?.Invoke();

    /// <inheritdoc />
    public void AllowNextClose() => Volatile.Write(ref _bypassNextClose, 1);
}
