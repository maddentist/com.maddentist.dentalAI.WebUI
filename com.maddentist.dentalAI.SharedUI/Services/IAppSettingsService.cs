namespace com.maddentist.dentalAI.SharedUI.Services;

public interface IAppSettingsService
{
    Task<string?> GetAsync(string key);

    Task SetAsync(string key, string value);
}
