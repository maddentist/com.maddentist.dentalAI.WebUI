using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Offline-safe Buy Me a Coffee funding support strip displayed at the top of the
/// <see cref="AboutNoticeDialog"/> and <see cref="WhatsNewDialog"/> modals, including an optional
/// privacy-preserving one-time supporter email verification form.
/// </summary>
/// <remarks>
/// Displays Buy Me a Coffee's official, unaltered yellow button image
/// (<c>bmc-default-yellow.png</c> bundled locally inside <c>SharedUI/wwwroot/images/</c>) so the
/// official brand artwork and untranslated <c>"Buy me a coffee"</c> wording remain intact while
/// preserving DentalAI's 100% offline-ready runtime with zero external CDN script calls.
/// When a donor verifies their email, the email is cleared from memory immediately after the
/// one-time salted-hash check and is never stored locally or on the server.
/// </remarks>
public partial class BuyMeACoffeeBanner : ComponentBase, IDisposable
{
    /// <summary>Controls visibility of the collapsible supporter email verification form.</summary>
    private bool _showVerifyForm;

    /// <summary>Ephemeral email text entered by the user; cleared immediately after verification.</summary>
    private string _emailInput = string.Empty;

    /// <summary>True while a user-initiated verification request is in flight.</summary>
    private bool _isVerifying;

    /// <summary>Localized feedback message shown beneath the verification input.</summary>
    private string? _statusMessage;

    /// <summary>Indicates whether <see cref="_statusMessage"/> represents a warning/error state.</summary>
    private bool _statusIsError;

    /// <summary>Guards state mutations after component disposal.</summary>
    private bool _disposed;

    /// <summary>Subscribes to supporter status and language changes so both dialogs stay synchronized.</summary>
    protected override void OnInitialized()
    {
        SupportToast.StateChanged += OnStateOrLanguageChanged;
        L.LanguageChanged += OnStateOrLanguageChanged;
    }

    /// <summary>Toggles the inline supporter verification panel and clears stale feedback messages.</summary>
    private void ToggleVerifyForm()
    {
        _showVerifyForm = !_showVerifyForm;
        _statusMessage = null;
        _statusIsError = false;
        if (!_showVerifyForm)
        {
            _emailInput = string.Empty;
        }
    }

    /// <summary>
    /// Runs a one-time privacy-preserving supporter check against the Cloudflare Worker endpoint,
    /// immediately discarding the email from memory and saving only a boolean unlocked flag on success.
    /// </summary>
    private async Task VerifyEmailAsync()
    {
        if (_isVerifying)
        {
            return;
        }

        var candidate = _emailInput;
        _isVerifying = true;
        _statusMessage = null;
        _statusIsError = false;

        try
        {
            var outcome = await VerificationService.VerifyEmailAsync(candidate);
            if (_disposed)
            {
                return;
            }

            switch (outcome)
            {
                case SupporterVerificationStatus.Verified:
                    // Persist ONLY the boolean unlocked flag — never store the email address.
                    await SupporterPreferences.SaveUnlockedAsync(AppSettings, unlocked: true);
                    SupportToast.SetSuppressed(true);
                    _emailInput = string.Empty;
                    _showVerifyForm = false;
                    _statusMessage = L["Support_VerifySuccess"];
                    _statusIsError = false;
                    break;

                case SupporterVerificationStatus.InvalidEmail:
                    _statusMessage = L["Support_VerifyInvalidEmail"];
                    _statusIsError = true;
                    break;

                case SupporterVerificationStatus.NotFound:
                    _emailInput = string.Empty;
                    _statusMessage = L["Support_VerifyNotFound"];
                    _statusIsError = true;
                    break;

                default:
                    _statusMessage = L["Support_VerifyOffline"];
                    _statusIsError = true;
                    break;
            }
        }
        finally
        {
            _isVerifying = false;
        }
    }

    /// <summary>Marshals external service notifications back onto the Blazor UI synchronization context.</summary>
    private void OnStateOrLanguageChanged()
    {
        if (_disposed)
        {
            return;
        }

        _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>Unsubscribes event handlers cleanly on disposal and clears any ephemeral input.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _emailInput = string.Empty;
        SupportToast.StateChanged -= OnStateOrLanguageChanged;
        L.LanguageChanged -= OnStateOrLanguageChanged;
        GC.SuppressFinalize(this);
    }
}
