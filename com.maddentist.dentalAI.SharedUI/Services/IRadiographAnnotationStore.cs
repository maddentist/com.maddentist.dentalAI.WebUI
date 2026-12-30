using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

public interface IRadiographAnnotationStore
{
    Task<RadiographRecord?> GetAsync(string imageHash);

    Task SaveAsync(RadiographRecord record);

    Task DeleteAsync(string imageHash);
}
