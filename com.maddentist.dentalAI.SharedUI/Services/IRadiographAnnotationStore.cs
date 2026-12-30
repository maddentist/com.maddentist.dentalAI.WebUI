using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

public interface IRadiographAnnotationStore
{
    event Action? StoreChanged;

    event Func<string, Task>? OpenStudyRequested;

    Task<RadiographRecord?> GetAsync(string imageHash);

    Task<IReadOnlyList<RadiographRecordSummary>> ListSummariesAsync();

    Task<PickedRadiograph?> LoadRadiographAsync(string imageHash);

    Task SaveAsync(RadiographRecord record);

    Task DeleteAsync(string imageHash);

    Task ClearAllAsync();

    Task RequestOpenStudyAsync(string imageHash);
}
