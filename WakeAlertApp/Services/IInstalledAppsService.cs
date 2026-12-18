using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public interface IInstalledAppsService
{
    Task<IReadOnlyList<InstalledAppInfo>> GetInstalledAppsAsync(bool forceRefresh = false);
}