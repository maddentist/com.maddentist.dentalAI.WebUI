namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Blazor WebAssembly implementation of <see cref="IRadiographPickerService"/>.
/// On Web, single-file selection is handled directly via a hidden HTML <c>&lt;input type="file"&gt;</c>
/// element bound in <c>Home.razor</c>, so native OS picking is disabled.
/// </summary>
public sealed class WebRadiographPickerService : IRadiographPickerService
{
    /// <inheritdoc />
    public bool UsesNativePicker => false;

    /// <inheritdoc />
    public Task<PickedRadiograph?> PickRadiographAsync() =>
        Task.FromResult<PickedRadiograph?>(null);
}
