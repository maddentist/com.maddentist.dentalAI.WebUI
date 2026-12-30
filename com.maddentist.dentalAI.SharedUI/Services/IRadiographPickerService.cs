namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed record PickedRadiograph(string FileName, string ContentType, byte[] Bytes);

public interface IRadiographPickerService
{
    bool UsesNativePicker { get; }

    Task<PickedRadiograph?> PickRadiographAsync();
}
