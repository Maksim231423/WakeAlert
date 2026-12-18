using System.Globalization;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public static class RuleMatcher
{
    private static readonly char[] Separators = [',', ';', '\n'];

    public static bool IsMatch(
        AlertRule rule,
        string packageName,
        string title,
        string body,
        DateTime localNow,
        DateTime utcNow)
    {
        if (!rule.IsEnabled || rule.SourceType != RuleSourceType.Notification)
            return false;

        // Защита от полностью пустого правила, чтобы не будить на каждый системный чих
        if (string.IsNullOrWhiteSpace(rule.PackageName) &&
            string.IsNullOrWhiteSpace(rule.SenderFilter) &&
            string.IsNullOrWhiteSpace(rule.IncludeKeywords))
        {
            return false;
        }

        // 1. Анти-спам (cooldown)
        if (rule.CooldownSeconds > 0 && rule.LastTriggeredAtUtc.HasValue)
        {
            var elapsed = (utcNow - rule.LastTriggeredAtUtc.Value).TotalSeconds;
            if (elapsed < rule.CooldownSeconds)
                return false;
        }

        // 2. Расписание
        if (rule.UseSchedule && !IsWithinSchedule(rule.ScheduleStart, rule.ScheduleEnd, localNow.TimeOfDay))
            return false;

        // 3. Проверка приложения-источника
        if (!string.IsNullOrWhiteSpace(rule.PackageName) &&
            !string.Equals(rule.PackageName.Trim(), packageName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // 4. Фильтр отправителя / чата (ищем в заголовке)
        var senders = SplitTokens(rule.SenderFilter);
        if (senders.Count > 0 && !ContainsAny(title, senders))
            return false;

        var combinedText = $"{title} {body}";

        // 5. Слова-исключения (имеют приоритет)
        var excludes = SplitTokens(rule.ExcludeKeywords);
        if (excludes.Count > 0 && ContainsAny(combinedText, excludes))
            return false;

        // 6. Ключевые слова
        var includes = SplitTokens(rule.IncludeKeywords);
        if (includes.Count > 0 && !ContainsAny(combinedText, includes))
            return false;

        return true;
    }

    private static bool IsWithinSchedule(string startRaw, string endRaw, TimeSpan current)
    {
        if (!TimeSpan.TryParseExact(startRaw, @"hh\:mm", CultureInfo.InvariantCulture, out var start) ||
            !TimeSpan.TryParseExact(endRaw, @"hh\:mm", CultureInfo.InvariantCulture, out var end))
        {
            return true;
        }

        // Обычный интервал (например, 09:00 - 18:00)
        if (start <= end)
            return current >= start && current <= end;

        // Ночной интервал через полночь (например, 23:00 - 07:00)
        return current >= start || current <= end;
    }

    private static List<string> SplitTokens(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
    }

    private static bool ContainsAny(string haystack, List<string> needles)
    {
        foreach (var needle in needles)
        {
            if (ContainsWholeToken(haystack, needle))
                return true;
        }
        return false;
    }

    private static bool ContainsWholeToken(string haystack, string needle)
    {
        int startIndex = 0;
        while (startIndex <= haystack.Length - needle.Length)
        {
            int idx = haystack.IndexOf(needle, startIndex, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            bool leftOk = idx == 0 || !IsWordChar(haystack[idx - 1]);
            int endIdx = idx + needle.Length;
            bool rightOk = endIdx == haystack.Length || !IsWordChar(haystack[endIdx]);

            if (leftOk && rightOk)
                return true;

            startIndex = idx + 1;
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}