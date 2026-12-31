using Microsoft.AspNetCore.Components;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Floating Material 3 toast component shown exclusively on the Blazor WebAssembly host
/// (at startup and after every completed AI inference) encouraging users to download the
/// 100% offline WinUI 3 desktop release from GitHub.
/// </summary>
public partial class OfflineAppToast : ComponentBase, IDisposable
{
    /// <summary>Guards marshalled UI refreshes after component disposal.</summary>
    private bool _disposed;

    /// <summary>Subscribes to toast visibility and localization change events.</summary>
    protected override void OnInitialized()
    {
        ToastService.StateChanged += OnToastOrLanguageChanged;
        L.LanguageChanged += OnToastOrLanguageChanged;
    }

    /// <summary>Marshals toast state or language updates back onto the Blazor renderer synchronization context.</summary>
    private void OnToastOrLanguageChanged()
    {
        if (_disposed)
        {
            return;
        }

        _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>Dismisses the toast immediately when the user clicks the Close button or follows the download link.</summary>
    private void DismissToast() => ToastService.Dismiss();

    /// <summary>Unsubscribes event handlers cleanly on disposal.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ToastService.StateChanged -= OnToastOrLanguageChanged;
        L.LanguageChanged -= OnToastOrLanguageChanged;
        GC.SuppressFinalize(this);
    }
}
