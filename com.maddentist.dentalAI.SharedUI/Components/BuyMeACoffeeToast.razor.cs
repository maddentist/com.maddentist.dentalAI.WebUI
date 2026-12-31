using Microsoft.AspNetCore.Components;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Non-dismissible 5-second Material 3 toast component shown after every completed AI inference
/// displaying the official unaltered Buy Me a Coffee support button and localized funding hint.
/// </summary>
public partial class BuyMeACoffeeToast : ComponentBase, IDisposable
{
    /// <summary>Guards marshalled UI refreshes after component disposal.</summary>
    private bool _disposed;

    /// <summary>Subscribes to support toast visibility and localization change events.</summary>
    protected override void OnInitialized()
    {
        SupportToast.StateChanged += OnToastOrLanguageChanged;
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

    /// <summary>Unsubscribes event handlers cleanly on disposal.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SupportToast.StateChanged -= OnToastOrLanguageChanged;
        L.LanguageChanged -= OnToastOrLanguageChanged;
        GC.SuppressFinalize(this);
    }
}
