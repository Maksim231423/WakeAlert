using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public static class PlanLimits
{
    public const int FreeMaxTotalRules = 3;
    public const int FreeMaxActiveRules = 1;

    public const int ProMaxTotalRules = 15;
    public const int ProMaxActiveRules = 15;

    public static int GetMaxTotalRules(bool isPro) => isPro ? ProMaxTotalRules : FreeMaxTotalRules;
    public static int GetMaxActiveRules(bool isPro) => isPro ? ProMaxActiveRules : FreeMaxActiveRules;

    public static bool CanCreateNewRule(IReadOnlyCollection<AlertRule> existingRules, bool isPro) =>
        existingRules.Count < GetMaxTotalRules(isPro);

    public static bool CanEnableRule(IReadOnlyCollection<AlertRule> existingRules, int? excludingRuleId, bool isPro)
    {
        int activeOthers = existingRules.Count(r => r.IsEnabled && (!excludingRuleId.HasValue || r.Id != excludingRuleId.Value));
        return activeOthers < GetMaxActiveRules(isPro);
    }
}