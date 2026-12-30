namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed record PickedRadiograph(
    string FileName,
    string ContentType,
    byte[] Bytes,
    string? SourcePath = null);

public interface IRadiographPickerService
{
    bool UsesNativePicker { get; }

    Task<PickedRadiograph?> PickRadiographAsync();
}
