using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public interface IRuleRepository
{
    Task<List<AlertRule>> GetAllAsync();
    Task<List<AlertRule>> GetActiveNotificationRulesAsync();
    Task<int> SaveAsync(AlertRule rule);
    Task MarkTriggeredAsync(int ruleId, DateTime utcNow);
    Task DeleteAsync(AlertRule rule);
}