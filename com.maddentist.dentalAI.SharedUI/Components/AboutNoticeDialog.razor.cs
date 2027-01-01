using com.maddentist.dentalAI.SharedUI.Helpers;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Material 3 modal dialog displaying DentalAI's regulatory/clinical non-diagnostic warning,
/// authorship and Apache License 2.0 notice, scientific/dataset citations (DENTEX dataset and
/// MICCAI 2023 winning two-stage architecture), and open-source dependency attributions.
/// Supports clicking any license pill to fetch and display the official SPDX license text
/// alongside direct external links to each project's official webpage.
/// </summary>
public partial class AboutNoticeDialog : IDisposable
{
    /// <summary>Currently inspected license definition when the in-dialog License Viewer sub-view is active.</summary>
    private LicenseDefinition? _activeLicense;

    /// <summary>Display name of the project or dataset whose license pill was clicked.</summary>
    private string? _activeSourceName;

    /// <summary>Official webpage URL of the project or dataset whose license pill was clicked.</summary>
    private string? _activeSourceUrl;

    /// <summary>Fetched verbatim SPDX license text for <see cref="_activeLicense"/>, or <c>null</c> if unavailable.</summary>
    private string? _licenseText;

    /// <summary>True while an asynchronous SPDX license text fetch is currently in flight.</summary>
    private bool _isLoadingLicense;

    /// <summary>Cancellation source used to abort an in-flight license text request if the user navigates away.</summary>
    private CancellationTokenSource? _licenseFetchCts;

    /// <summary>Privacy-preserving GitHub contributors list, seeded immediately with the lead author fallback.</summary>
    private IReadOnlyList<ContributorEntry> _contributors = ContributorCatalog.FallbackContributors;

    /// <summary>True while querying GitHub's Contributors API for the first time in this session.</summary>
    private bool _isLoadingContributors;

    /// <summary>True once GitHub contributors have been loaded for this dialog lifecycle.</summary>
    private bool _contributorsLoaded;

    /// <summary>Cancellation source used to abort an in-flight GitHub contributors request on disposal.</summary>
    private CancellationTokenSource? _contributorsFetchCts;

    /// <summary>Guards async continuations against mutating component state after disposal.</summary>
    private bool _disposed;

    /// <summary>Reflects the user's explicit opt-in anonymous telemetry preference (default off).</summary>
    private bool _telemetryEnabled;

    /// <summary>Selected category for an explicit user feedback comment.</summary>
    private string _commentCategory = "general";

    /// <summary>Draft text entered in the Send a Comment box.</summary>
    private string _commentText = string.Empty;

    /// <summary>True while a user comment submission request is in flight.</summary>
    private bool _isSendingComment;

    /// <summary>True when the most recent comment submission succeeded.</summary>
    private bool? _commentSendSucceeded;

    /// <summary>Controls whether the modal dialog is visible.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>
    /// <c>true</c> when opened automatically on application launch (requires explicit acknowledgement
    /// via the primary button); <c>false</c> when opened manually from the top-bar Info button.
    /// </summary>
    [Parameter]
    public bool IsLaunchPrompt { get; set; }

    /// <summary>
    /// Current state of the "Don't show this warning again at startup" preference checkbox.
    /// </summary>
    [Parameter]
    public bool DontShowAgain { get; set; }

    /// <summary>
    /// Callback invoked whenever the user toggles the "Don't show this warning again at startup" checkbox.
    /// </summary>
    [Parameter]
    public EventCallback<bool> DontShowAgainChanged { get; set; }

    /// <summary>
    /// Callback invoked when the user acknowledges or closes the dialog.
    /// </summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>
    /// Resets the license viewer sub-view whenever the parent hides the dialog so reopening
    /// always lands on the primary Notice &amp; Attributions view, and triggers a non-blocking
    /// GitHub contributors lookup the first time the dialog opens.
    /// </summary>
    protected override void OnParametersSet()
    {
        if (!IsOpen && _activeLicense is not null)
        {
            CloseLicenseViewer();
        }

        if (IsOpen && !_contributorsLoaded && !_isLoadingContributors)
        {
            _ = LoadContributorsAsync();
        }
    }

    /// <summary>
    /// Fetches merged GitHub contributors asynchronously without blocking initial dialog rendering.
    /// </summary>
    private async Task LoadContributorsAsync()
    {
        CancelPendingContributorsFetch();
        var cts = new CancellationTokenSource();
        _contributorsFetchCts = cts;
        _isLoadingContributors = true;

        try
        {
            var fetched = await ContributorsService.GetContributorsAsync(cts.Token);
            if (_disposed || cts.IsCancellationRequested)
            {
                return;
            }

            _contributors = fetched;
            _contributorsLoaded = true;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (!_disposed && ReferenceEquals(_contributorsFetchCts, cts))
            {
                _isLoadingContributors = false;
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    /// <summary>Cancels and disposes any active <see cref="_contributorsFetchCts"/> instance.</summary>
    private void CancelPendingContributorsFetch()
    {
        if (_contributorsFetchCts is null)
        {
            return;
        }

        try
        {
            _contributorsFetchCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed on a prior cleanup pass.
        }

        _contributorsFetchCts.Dispose();
        _contributorsFetchCts = null;
    }

    /// <summary>
    /// Opens the in-dialog SPDX License Viewer for the specified license identifier and starts
    /// fetching its official plain-text content via <see cref="LicenseTextService"/>.
    /// </summary>
    /// <param name="spdxId">SPDX license identifier matching an entry in <see cref="AttributionCatalog.Licenses"/>.</param>
    /// <param name="sourceName">Display name of the associated project or dataset.</param>
    /// <param name="sourceUrl">Official webpage URL of the associated project or dataset.</param>
    private async Task OpenLicenseViewerAsync(string spdxId, string sourceName, string? sourceUrl)
    {
        var license = AttributionCatalog.FindLicense(spdxId);
        if (license is null)
        {
            return;
        }

        _activeLicense = license;
        _activeSourceName = sourceName;
        _activeSourceUrl = sourceUrl;

        await LoadActiveLicenseTextAsync();
    }

    /// <summary>
    /// Retries downloading the official SPDX license text for the currently active license.
    /// </summary>
    private Task RetryLoadLicenseAsync() => LoadActiveLicenseTextAsync();

    /// <summary>
    /// Fetches the verbatim plain-text license for <see cref="_activeLicense"/> while cancelling
    /// any previously running fetch request.
    /// </summary>
    private async Task LoadActiveLicenseTextAsync()
    {
        if (_activeLicense is not { } license)
        {
            return;
        }

        // Cancel any previous fetch before starting a new request.
        CancelPendingLicenseFetch();
        var cts = new CancellationTokenSource();
        _licenseFetchCts = cts;

        _licenseText = null;
        _isLoadingLicense = true;
        StateHasChanged();

        try
        {
            var fetched = await LicenseTextService.GetLicenseTextAsync(license, cts.Token);
            if (_disposed || cts.IsCancellationRequested)
            {
                return;
            }

            _licenseText = fetched;
        }
        catch (OperationCanceledException)
        {
            // User switched views or closed the dialog while the fetch was in flight.
            return;
        }
        finally
        {
            if (!_disposed && ReferenceEquals(_licenseFetchCts, cts))
            {
                _isLoadingLicense = false;
                StateHasChanged();
            }
        }
    }

    /// <summary>
    /// Returns from the SPDX License Viewer sub-view back to the main Notice &amp; Attributions view.
    /// </summary>
    private void CloseLicenseViewer()
    {
        CancelPendingLicenseFetch();
        _activeLicense = null;
        _activeSourceName = null;
        _activeSourceUrl = null;
        _licenseText = null;
        _isLoadingLicense = false;
    }

    /// <summary>
    /// Cancels and disposes any active <see cref="_licenseFetchCts"/> instance.
    /// </summary>
    private void CancelPendingLicenseFetch()
    {
        if (_licenseFetchCts is null)
        {
            return;
        }

        try
        {
            _licenseFetchCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed on a prior cleanup pass.
        }

        _licenseFetchCts.Dispose();
        _licenseFetchCts = null;
    }

    /// <summary>
    /// Closes any active license viewer sub-view and invokes <see cref="OnClose"/> to dismiss the dialog.
    /// </summary>
    private Task CloseAsync()
    {
        CloseLicenseViewer();
        return OnClose.InvokeAsync();
    }

    /// <summary>
    /// Handles clicks on the dimmed backdrop scrim. Dismisses the dialog only when opened manually
    /// via the Info button so first-launch users explicitly acknowledge the clinical warning.
    /// </summary>
    private Task OnScrimClickAsync() =>
        IsLaunchPrompt ? Task.CompletedTask : CloseAsync();

    /// <summary>
    /// Handles Escape key presses inside the modal: returns from the License Viewer to the main
    /// notice view first, or dismisses the dialog when opened manually from the Info button.
    /// </summary>
    /// <param name="e">Keyboard event metadata.</param>
    private Task OnDialogKeyDown(KeyboardEventArgs e)
    {
        if (!string.Equals(e.Key, "Escape", StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        if (_activeLicense is not null)
        {
            CloseLicenseViewer();
            return Task.CompletedTask;
        }

        return IsLaunchPrompt ? Task.CompletedTask : CloseAsync();
    }

    /// <summary>
    /// Propagates checkbox changes for the "Don't show again at startup" option back to the parent layout.
    /// </summary>
    /// <param name="e">Checkbox change event arguments carrying the boolean checked state.</param>
    private Task OnDontShowAgainInputChangedAsync(ChangeEventArgs e)
    {
        var isChecked = e.Value is bool b && b;
        return DontShowAgainChanged.InvokeAsync(isChecked);
    }

    /// <summary>
    /// Synchronizes the opt-in telemetry checkbox from persisted preferences whenever the dialog opens.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        if (IsOpen && !_disposed)
        {
            _telemetryEnabled = await TelemetryPreferences.IsEnabledAsync(AppSettings);
        }
    }

    /// <summary>
    /// Saves and immediately applies changes to the opt-in anonymous telemetry preference.
    /// </summary>
    /// <param name="e">Checkbox change event carrying the boolean opted-in state.</param>
    private async Task OnTelemetryToggleChangedAsync(ChangeEventArgs e)
    {
        var enabled = e.Value is bool b && b;
        _telemetryEnabled = enabled;
        await TelemetryPreferences.SaveEnabledAsync(AppSettings, enabled);
        RemoteTelemetry.SetEnabled(enabled);
        if (enabled)
        {
            RemoteTelemetry.RecordUsageEvent("telemetry_enabled");
            _ = RemoteTelemetry.FlushAsync();
        }
    }

    /// <summary>
    /// Submits an explicit zero-PHI user comment directly to the telemetry Worker.
    /// Allowed even when automated telemetry is turned off because submission is user-initiated.
    /// </summary>
    private async Task SendCommentAsync()
    {
        if (_isSendingComment || string.IsNullOrWhiteSpace(_commentText))
        {
            return;
        }

        _isSendingComment = true;
        _commentSendSucceeded = null;
        try
        {
            var sent = await RemoteTelemetry.SendCommentAsync(_commentText, _commentCategory);
            if (_disposed)
            {
                return;
            }

            _commentSendSucceeded = sent;
            if (sent)
            {
                _commentText = string.Empty;
            }
        }
        finally
        {
            if (!_disposed)
            {
                _isSendingComment = false;
            }
        }
    }

    /// <summary>
    /// Cancels any pending license or contributor downloads and releases managed resources.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        CancelPendingLicenseFetch();
        CancelPendingContributorsFetch();
        GC.SuppressFinalize(this);
    }
}
