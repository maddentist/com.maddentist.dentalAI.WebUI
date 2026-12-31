using System.Globalization;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Material 3 modal dialog presenting DentalAI's automatically generated <c>xx.yy.zzzz</c> version
/// breakdown and release changelog. Appears automatically on launch only when <c>xx</c> (AI model version)
/// or <c>yy</c> (UI feature version) changes, and can also be opened on demand via the top-bar version pill.
/// </summary>
public partial class WhatsNewDialog
{
    /// <summary>Controls whether the modal dialog is visible.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>Structured <c>xx.yy.zzzz</c> version metadata generated at build time.</summary>
    [Parameter]
    public AppVersionInfo? Version { get; set; }

    /// <summary>Ordered changelog release groups generated from synced AI model reports and Git history.</summary>
    [Parameter]
    public IReadOnlyList<ChangelogRelease> Releases { get; set; } = [];

    /// <summary>Indicates which version segment(s) changed since the user's last acknowledged launch.</summary>
    [Parameter]
    public VersionChangeKind ChangeKind { get; set; }

    /// <summary>Callback invoked when the user dismisses the dialog via Got It, Close, scrim click, or Escape.</summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>Callback invoked when a manual update check finds a newer GitHub Release installer.</summary>
    [Parameter]
    public EventCallback<AppUpdateInfo> OnUpdateFound { get; set; }

    /// <summary>True while a manual GitHub Releases check is in flight.</summary>
    private bool _checkingUpdates;

    /// <summary>Inline status feedback displayed next to Check for Updates (up to date or offline).</summary>
    private string? _updateStatusText;

    /// <summary>True when <see cref="_updateStatusText"/> reflects an offline/unavailable state.</summary>
    private bool _updateStatusIsError;

    /// <summary>Tracks prior open state to clear transient update-check notices when reopened.</summary>
    private bool _wasOpen;

    /// <summary>Resets transient manual update check status whenever the dialog opens.</summary>
    protected override void OnParametersSet()
    {
        if (IsOpen && !_wasOpen)
        {
            _updateStatusText = null;
            _updateStatusIsError = false;
        }

        _wasOpen = IsOpen;
    }

    /// <summary>
    /// Manually queries GitHub Releases for any newer DentalAI version (<c>xx</c>, <c>yy</c>, or <c>zzzz</c>).
    /// Opens <c>AppUpdateDialog</c> via <see cref="OnUpdateFound"/> when an update is available.
    /// </summary>
    private async Task CheckForUpdatesManuallyAsync()
    {
        if (_checkingUpdates || Version is null || !UpdateService.SupportsSelfUpdate)
        {
            return;
        }

        _checkingUpdates = true;
        _updateStatusText = null;
        _updateStatusIsError = false;
        try
        {
            var result = await UpdateService.CheckForUpdateAsync(Version, manualCheck: true);
            if (result.Status == AppUpdateCheckStatus.UpdateAvailable && result.AvailableUpdate is not null)
            {
                await OnUpdateFound.InvokeAsync(result.AvailableUpdate);
            }
            else if (result.Status == AppUpdateCheckStatus.UpToDate)
            {
                _updateStatusIsError = false;
                _updateStatusText = L.Format("Update_UpToDateStatus", Version.FullVersion);
            }
            else
            {
                _updateStatusIsError = true;
                _updateStatusText = L["Update_OfflineStatus"];
            }
        }
        finally
        {
            _checkingUpdates = false;
        }
    }

    /// <summary>Dismisses the dialog by invoking <see cref="OnClose"/>.</summary>
    private Task CloseAsync() => OnClose.InvokeAsync();

    /// <summary>Closes the dialog when the user presses Escape.</summary>
    /// <param name="e">Keyboard event arguments.</param>
    private Task OnDialogKeyDown(KeyboardEventArgs e) =>
        string.Equals(e.Key, "Escape", StringComparison.Ordinal) ? CloseAsync() : Task.CompletedTask;

    /// <summary>
    /// Returns a localized subtitle describing whether the AI model (<c>xx</c>), UI features (<c>yy</c>),
    /// or both updated in the running version.
    /// </summary>
    private string GetChangeSummaryText()
    {
        if (Version is null)
        {
            return string.Empty;
        }

        var aiStr = Version.AiVersion.ToString("D2", CultureInfo.InvariantCulture);
        var uiStr = Version.UiVersion.ToString("D2", CultureInfo.InvariantCulture);

        return ChangeKind switch
        {
            VersionChangeKind.AiAndUiUpdated => L.Format("WhatsNew_ChangeAiAndUi", aiStr, uiStr),
            VersionChangeKind.AiModelUpdated => L.Format("WhatsNew_ChangeAiOnly", aiStr),
            VersionChangeKind.UiFeaturesUpdated => L.Format("WhatsNew_ChangeUiOnly", uiStr),
            _ => L.Format("WhatsNew_ChangeDefault", Version.FullVersion)
        };
    }

    /// <summary>Returns the localized category chip label for a <see cref="ChangelogCategory"/>.</summary>
    /// <param name="category">Changelog entry category.</param>
    private string GetCategoryLabel(ChangelogCategory category) => category switch
    {
        ChangelogCategory.Ai => L["WhatsNew_CategoryAi"],
        ChangelogCategory.Ui => L["WhatsNew_CategoryUi"],
        _ => L["WhatsNew_CategoryMaintenance"]
    };

    /// <summary>Returns the CSS modifier class matching a <see cref="ChangelogCategory"/> chip.</summary>
    /// <param name="category">Changelog entry category.</param>
    private static string GetCategoryCssClass(ChangelogCategory category) => category switch
    {
        ChangelogCategory.Ai => "cat-ai",
        ChangelogCategory.Ui => "cat-ui",
        _ => "cat-maintenance"
    };
}
