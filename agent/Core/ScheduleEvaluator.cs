using System.Globalization;
using System.Text.RegularExpressions;
using TimeSprout.Models;

namespace TimeSprout.Core;

public sealed record RuleDecision(bool Allowed, string Reason);

public static partial class ScheduleEvaluator
{
    private static readonly HashSet<string> BlockedKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "禁止", "全天禁止", "禁用", "none", "off", "00:00-00:00"
    };

    private static readonly HashSet<string> AllDayKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "全天", "全天允许", "不限", "*", "all", "00:00-24:00", "0:00-24:00"
    };

    [GeneratedRegex(@"^(\d{1,2}):(\d{2})$")]
    private static partial Regex TimePartRegex();

    public static int ParseTimeToMinutes(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        var t = text.Trim().Replace('：', ':');
        if (t == "24:00") return 1440;
        var m = TimePartRegex().Match(t);
        if (!m.Success) return -1;
        int h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int min = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (h is < 0 or > 23 || min is < 0 or > 59) return -1;
        return h * 60 + min;
    }

    public static bool IsValidScheduleFormat(string? schedule)
    {
        if (string.IsNullOrWhiteSpace(schedule)) return true;
        var norm = schedule.Trim();
        if (BlockedKeywords.Contains(norm) || AllDayKeywords.Contains(norm)) return true;

        norm = NormalizeSeparators(norm);
        foreach (var rawSeg in norm.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var seg = rawSeg.Trim();
            if (string.IsNullOrEmpty(seg)) continue;
            var parts = seg.Split('-');
            if (parts.Length != 2) return false;
            if (ParseTimeToMinutes(parts[0]) < 0 || ParseTimeToMinutes(parts[1]) < 0) return false;
        }
        return true;
    }

    public static bool IsTimeInSchedule(string? schedule, DateTime localNow)
    {
        if (string.IsNullOrWhiteSpace(schedule)) return false;
        var norm = schedule.Trim();
        if (BlockedKeywords.Contains(norm)) return false;
        if (AllDayKeywords.Contains(norm)) return true;

        norm = NormalizeSeparators(norm);
        int nowMin = localNow.Hour * 60 + localNow.Minute;
        foreach (var rawSeg in norm.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var seg = rawSeg.Trim();
            if (string.IsNullOrEmpty(seg)) continue;
            var parts = seg.Split('-');
            if (parts.Length != 2) continue;
            int start = ParseTimeToMinutes(parts[0]);
            int end = ParseTimeToMinutes(parts[1]);
            if (start < 0 || end < 0 || start == end) continue;

            if (start < end)
            {
                if (nowMin >= start && nowMin < end) return true;
            }
            else
            {
                // Overnight window, e.g. 22:00-02:00
                if (nowMin >= start || nowMin < end) return true;
            }
        }
        return false;
    }

    public static RuleDecision Evaluate(AppRule rule, DateTime localNow, DateTimeOffset utcNow, int usedSecondsToday)
    {
        if (!rule.Enabled)
        {
            return new RuleDecision(true, "");
        }

        // Check temporary unlock override (AllowUntilUtc)
        if (!string.IsNullOrWhiteSpace(rule.AllowUntilUtc) &&
            DateTimeOffset.TryParse(rule.AllowUntilUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var allowUntil) &&
            utcNow < allowUntil)
        {
            return new RuleDecision(true, "临时放行生效中");
        }

        bool isWeekend = localNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        string activeSchedule = isWeekend ? rule.WeekendSchedule : rule.WeekdaySchedule;
        if (!IsTimeInSchedule(activeSchedule, localNow))
        {
            string displaySched = string.IsNullOrWhiteSpace(activeSchedule) ? "禁止" : activeSchedule;
            return new RuleDecision(false, $"当前时间 ({localNow:HH:mm}) 不在允许时段 [{displaySched}] 内");
        }

        if (rule.DailyLimitMinutes > 0)
        {
            string todayStr = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            int bonusMin = string.Equals(rule.BonusDate, todayStr, StringComparison.Ordinal) ? Math.Max(0, rule.BonusMinutesToday) : 0;
            int effectiveLimitMin = rule.DailyLimitMinutes + bonusMin;
            if (usedSecondsToday >= effectiveLimitMin * 60)
            {
                return new RuleDecision(false, $"今日累计使用已达上限 ({effectiveLimitMin} 分钟)");
            }
        }

        return new RuleDecision(true, "");
    }

    public static IEnumerable<string> ExpandExecutableNames(string? processNameField)
    {
        if (string.IsNullOrWhiteSpace(processNameField)) yield break;
        var norm = processNameField.Replace('，', ',').Replace('；', ';');
        foreach (var part in norm.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var clean = part.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(clean)) continue;
            if (!clean.EndsWith(".exe", StringComparison.Ordinal))
            {
                clean += ".exe";
            }
            yield return clean;
        }
    }

    private static string NormalizeSeparators(string input)
    {
        return input
            .Replace('，', ',')
            .Replace('；', ',')
            .Replace(';', ',')
            .Replace('—', '-')
            .Replace('–', '-')
            .Replace('~', '-')
            .Replace('至', '-');
    }
}
