namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class WebRadiographPickerService : IRadiographPickerService
{
    public bool UsesNativePicker => false;

    public Task<PickedRadiograph?> PickRadiographAsync() =>
        Task.FromResult<PickedRadiograph?>(null);
}
