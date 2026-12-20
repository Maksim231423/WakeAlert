using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public static partial class RuleMatcher
{
    private static readonly char[] Separators = [',', ';', '\n'];

    [GeneratedRegex(@"[\+\d][\d\s\-\(\)\.]{5,}\d")]
    private static partial Regex PhoneCandidateRegex();

    private readonly record struct NormalizedPhone(string Digits, bool HasIntlPrefix);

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

        if (string.IsNullOrWhiteSpace(rule.PackageName) &&
            string.IsNullOrWhiteSpace(rule.SenderFilter) &&
            string.IsNullOrWhiteSpace(rule.IncludeKeywords))
        {
            return false;
        }

        if (!PassedCooldownAndSchedule(rule, localNow, utcNow))
            return false;

        if (!string.IsNullOrWhiteSpace(rule.PackageName) &&
            !string.Equals(rule.PackageName.Trim(), packageName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var senders = SplitTokens(rule.SenderFilter);
        if (senders.Count > 0 && !ContainsAny(title, senders))
            return false;

        var combinedText = $"{title} {body}";

        var excludes = SplitTokens(rule.ExcludeKeywords);
        if (excludes.Count > 0 && ContainsAny(combinedText, excludes))
            return false;

        var includes = SplitTokens(rule.IncludeKeywords);
        if (includes.Count > 0 && !ContainsAny(combinedText, includes))
            return false;

        return true;
    }

    public static bool IsCallMatch(
        AlertRule rule,
        CallChannelKind channelKind,
        string callerTitle,
        string callerBody,
        DateTime localNow,
        DateTime utcNow)
    {
        if (!rule.IsEnabled || rule.SourceType != RuleSourceType.IncomingCall)
            return false;

        var cfg = CallRuleConfig.FromJson(rule.CallConfigJson);
        if (!CallChannelCatalog.IsChannelAllowed(cfg, channelKind))
            return false;

        if (!PassedCooldownAndSchedule(rule, localNow, utcNow))
            return false;

        var filters = SplitTokens(rule.SenderFilter);
        if (filters.Count == 0)
            return true;

        var combined = $"{callerTitle} {callerBody}";
        var incomingPhones = ExtractPhoneCandidates(combined);

        foreach (var token in filters)
        {
            var normalizedToken = NormalizePhone(token);
            bool looksLikePhone = normalizedToken.Digits.Length >= 6 &&
                                  token.All(c => char.IsDigit(c) || c is '+' or '-' or ' ' or '(' or ')' or '.');

            if (looksLikePhone)
            {
                if (MatchesAnyPhone(normalizedToken, incomingPhones))
                    return true;
            }
            else
            {
                if (ContainsWholeToken(combined, token))
                    return true;
            }
        }

        return false;
    }

    private static bool PassedCooldownAndSchedule(AlertRule rule, DateTime localNow, DateTime utcNow)
    {
        if (rule.CooldownSeconds > 0 && rule.LastTriggeredAtUtc.HasValue)
        {
            var elapsed = (utcNow - rule.LastTriggeredAtUtc.Value).TotalSeconds;
            if (elapsed < rule.CooldownSeconds)
                return false;
        }

        if (rule.UseSchedule && !IsWithinSchedule(rule.ScheduleStart, rule.ScheduleEnd, localNow.TimeOfDay))
            return false;

        return true;
    }

    private static NormalizedPhone NormalizePhone(string raw)
    {
        var trimmed = raw.Trim();
        var digits = ExtractDigits(trimmed);

        bool startsWithPlus = trimmed.StartsWith('+');
        bool startsWithDoubleZero = !startsWithPlus && digits.StartsWith("00", StringComparison.Ordinal) && digits.Length >= 9;

        if (startsWithDoubleZero)
            digits = digits[2..];

        return new NormalizedPhone(digits, startsWithPlus || startsWithDoubleZero);
    }

    private static List<NormalizedPhone> ExtractPhoneCandidates(string text)
    {
        var result = new List<NormalizedPhone>();
        foreach (Match match in PhoneCandidateRegex().Matches(text))
        {
            var norm = NormalizePhone(match.Value);
            if (norm.Digits.Length >= 6)
                result.Add(norm);
        }

        var full = NormalizePhone(text);
        if (full.Digits.Length is >= 6 and <= 15 && !result.Any(x => x.Digits == full.Digits))
            result.Add(full);

        return result;
    }

    private static bool MatchesAnyPhone(NormalizedPhone rulePhone, List<NormalizedPhone> incomingCandidates)
    {
        foreach (var cand in incomingCandidates)
        {
            // 1. Точное совпадение цифр
            if (string.Equals(rulePhone.Digits, cand.Digits, StringComparison.Ordinal))
                return true;

            // 2. Если оба номера явно содержат код страны (+ или 00), они обязаны совпасть целиком
            if (rulePhone.HasIntlPrefix && cand.HasIntlPrefix)
                continue;

            // 3. Один из номеров локальный (без кода страны) — убираем ведущие нули (050, 0170, 07700 и т.д.)
            var r = rulePhone.Digits.TrimStart('0');
            var c = cand.Digits.TrimStart('0');

            if (r.Length >= 7 && c.Length >= 7 &&
                (r.EndsWith(c, StringComparison.Ordinal) || c.EndsWith(r, StringComparison.Ordinal)))
            {
                return true;
            }

            // 4. Страны с национальным префиксом 8 / 80 (+7 vs 8, +375 vs 80 и др.)
            if (r.Length >= 9 && c.Length >= 9 &&
                string.Equals(r[^9..], c[^9..], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string ExtractDigits(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsDigit(ch))
                sb.Append(ch);
        }
        return sb.ToString();
    }

    private static bool IsWithinSchedule(string startRaw, string endRaw, TimeSpan current)
    {
        if (!TimeSpan.TryParseExact(startRaw, @"hh\:mm", CultureInfo.InvariantCulture, out var start) ||
            !TimeSpan.TryParseExact(endRaw, @"hh\:mm", CultureInfo.InvariantCulture, out var end))
        {
            return true;
        }

        if (start <= end)
            return current >= start && current <= end;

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