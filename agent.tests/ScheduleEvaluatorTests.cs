using TimeSprout.Core;
using TimeSprout.Models;
using Xunit;

namespace TimeSprout.Tests;

public class ScheduleEvaluatorTests
{
    [Theory]
    [InlineData("18:00-20:30", 2026, 12, 14, 19, 15, true)]   // Monday inside window
    [InlineData("18:00-20:30", 2026, 12, 14, 20, 30, false)]  // End boundary exclusive
    [InlineData("09：30～11：30，15：00至17：30", 2026, 12, 13, 16, 0, true)] // Full-width Chinese punctuation
    [InlineData("22:00-02:00", 2026, 12, 14, 23, 30, true)]   // Overnight late night
    [InlineData("22:00-02:00", 2026, 12, 15, 1, 15, true)]    // Overnight early morning
    [InlineData("22:00-02:00", 2026, 12, 15, 12, 0, false)]   // Overnight daytime outside
    [InlineData("禁止", 2026, 12, 14, 19, 0, false)]
    [InlineData("全天", 2026, 12, 14, 3, 0, true)]
    public void IsTimeInSchedule_HandlesVariousFormatsAndBoundaries(
        string schedule, int y, int m, int d, int hour, int min, bool expected)
    {
        var now = new DateTime(y, m, d, hour, min, 0);
        Assert.Equal(expected, ScheduleEvaluator.IsTimeInSchedule(schedule, now));
    }

    [Fact]
    public void Evaluate_EnforcesDailyQuotaAndRespectsBonusAndTemporaryAllow()
    {
        var rule = new AppRule
        {
            AppName = "测试应用",
            ProcessName = "test.exe",
            Enabled = true,
            WeekdaySchedule = "18:00-20:00",
            WeekendSchedule = "09:00-20:00",
            DailyLimitMinutes = 30
        };

        var monEvening = new DateTime(2026, 12, 14, 19, 0, 0); // Monday
        var utcNow = new DateTimeOffset(2026, 12, 14, 11, 0, 0, TimeSpan.Zero);

        // Under quota (20 min used < 30 min limit)
        Assert.True(ScheduleEvaluator.Evaluate(rule, monEvening, utcNow, usedSecondsToday: 20 * 60).Allowed);

        // At quota (30 min used >= 30 min limit)
        Assert.False(ScheduleEvaluator.Evaluate(rule, monEvening, utcNow, usedSecondsToday: 30 * 60).Allowed);

        // Grant +15 bonus minutes today -> now allowed again!
        rule.BonusDate = "2026-12-14";
        rule.BonusMinutesToday = 15;
        Assert.True(ScheduleEvaluator.Evaluate(rule, monEvening, utcNow, usedSecondsToday: 30 * 60).Allowed);

        // Outside schedule (22:30), but AllowUntilUtc is active in the future -> allowed!
        var monLate = new DateTime(2026, 12, 14, 22, 30, 0);
        rule.AllowUntilUtc = utcNow.AddMinutes(10).ToString("O");
        Assert.True(ScheduleEvaluator.Evaluate(rule, monLate, utcNow, usedSecondsToday: 40 * 60).Allowed);

        // Once AllowUntilUtc expires -> blocked again!
        Assert.False(ScheduleEvaluator.Evaluate(rule, monLate, utcNow.AddMinutes(15), usedSecondsToday: 40 * 60).Allowed);
    }

    [Fact]
    public void PinHashing_VerifiesCorrectPinAndRejectsWrongPin()
    {
        var s = new AgentSettings();
        StateStore.SetPin(s, "849201");
        Assert.True(StateStore.VerifyPin(s, "849201"));
        Assert.False(StateStore.VerifyPin(s, "123456"));
    }

    [Fact]
    public async Task LocalWebServer_ServesHtmlAndEnforcesPinAuth()
    {
        var engine = new EnforcerEngine(intervalSeconds: 5, quietMode: true);
        using var web = new LocalWebServer(engine, () => new List<RunningAppInfo>());
        web.Start(new AgentSettings { LocalWebEnabled = true, LocalWebPort = 0 });
        Assert.True(web.BoundPort > 0);

        using var http = new System.Net.Http.HttpClient();
        var homeResp = await http.GetAsync($"http://127.0.0.1:{web.BoundPort}/");
        Assert.Equal(System.Net.HttpStatusCode.OK, homeResp.StatusCode);
        string html = await homeResp.Content.ReadAsStringAsync();
        Assert.Contains("时光芽", html);

        var apiResp = await http.GetAsync($"http://127.0.0.1:{web.BoundPort}/api/state");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, apiResp.StatusCode);
    }
}
