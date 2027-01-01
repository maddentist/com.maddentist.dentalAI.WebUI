using com.maddentist.dentalAI.SharedUI.Generated;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Modal consent dialog allowing clinicians to opt in to sending an annotation record
/// (and, only when not yet known on the server, its metadata-stripped anonymized PNG)
/// to the DentalAI review queue.
/// </summary>
public partial class ReviewSubmissionConsentDialog : ComponentBase
{
    private bool _consentConfirmed;
    private bool _isSubmitting;
    private bool _submitted;
    private string? _statusMessage;
    private string _statusKind = "info";
    private string? _lastRequestHash;

    /// <summary>Controls visibility of the dialog.</summary>
    [Parameter] public bool IsOpen { get; set; }

    /// <summary>Active study submission request payload.</summary>
    [Parameter] public ReviewSubmissionRequest? Request { get; set; }

    /// <summary>Invoked when the user closes or cancels the dialog.</summary>
    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>Invoked with the submitted study's <c>OriginalHash</c> immediately after a successful upload.</summary>
    [Parameter] public EventCallback<string> OnSubmitted { get; set; }

    private bool CanSubmit => _consentConfirmed && !_isSubmitting && !_submitted && Request is not null;

    private int ModifiedToothCount => Request?.Record.Results.Count(t => t.IsModified) ?? 0;

    private string StudyDisplayName =>
        !string.IsNullOrWhiteSpace(Request?.Record.FileName)
            ? Request!.Record.FileName!
            : $"{L["Pending_UnnamedRadiograph"]} ({Request?.OriginalHash[..Math.Min(8, Request.OriginalHash.Length)]})";

    private string StatusIcon => _statusKind switch
    {
        "success" => "check_circle",
        "error" => "error",
        "warning" => "warning",
        _ => "info"
    };

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        // Always reset explicit consent when opening for a new study or reopening the modal.
        var hash = Request?.OriginalHash;
        if (!IsOpen || !string.Equals(hash, _lastRequestHash, StringComparison.Ordinal))
        {
            _consentConfirmed = false;
            _submitted = false;
            _statusMessage = null;
            _statusKind = "info";
            _lastRequestHash = IsOpen ? hash : null;
        }
    }

    private async Task SubmitAsync()
    {
        if (!CanSubmit || Request is null)
        {
            return;
        }

        _isSubmitting = true;
        _statusMessage = L["ReviewSubmit_CheckingHash"];
        _statusKind = "info";

        try
        {
            // Never attach an un-anonymized canvas image if unresolved PHI warnings remain.
            var safePng = Request.HasUnresolvedPhi ? null : Request.AnonymizedPngBytes;
            var clientId = await ClientIdentityPreferences.GetOrCreateClientIdAsync(AppSettings);
            var outcome = await ReviewService.SubmitForReviewAsync(
                Request.OriginalHash,
                Request.Record,
                safePng,
                consentConfirmed: true,
                modelVersion: AppReleaseManifest.CurrentVersion.AiVersion.ToString("D2", System.Globalization.CultureInfo.InvariantCulture),
                clientVersion: AppReleaseManifest.CurrentVersion.FullVersion,
                clientId: clientId);

            if (outcome.Success)
            {
                _submitted = true;
                _statusKind = "success";
                _statusMessage = outcome.StoredNewImage
                    ? L["ReviewSubmit_SuccessNewImage"]
                    : L["ReviewSubmit_SuccessKnownImage"];

                await OnSubmitted.InvokeAsync(Request.OriginalHash);
            }
            else if (outcome.NeedsAnonymizedImage)
            {
                _statusKind = "warning";
                _statusMessage = Request.HasUnresolvedPhi
                    ? L["ReviewSubmit_UnresolvedPhiWarning"]
                    : L["ReviewSubmit_NeedsAnonymizedImage"];
            }
            else
            {
                _statusKind = "error";
                _statusMessage = L.Format("ReviewSubmit_ErrorGeneric", outcome.ErrorMessage ?? "Unknown error");
            }
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(ReviewSubmissionConsentDialog), "submit_review", ex);
            _statusKind = "error";
            _statusMessage = L.Format("ReviewSubmit_ErrorGeneric", ex.Message);
        }
        finally
        {
            _isSubmitting = false;
        }
    }

    private async Task CloseAsync()
    {
        if (_isSubmitting)
        {
            return;
        }

        await OnClose.InvokeAsync();
    }

    private async Task OnScrimClickAsync()
    {
        if (!_isSubmitting)
        {
            await CloseAsync();
        }
    }

    private async Task OnKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape" && !_isSubmitting)
        {
            await CloseAsync();
        }
    }
}
