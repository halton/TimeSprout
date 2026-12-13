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

    [Fact]
    public void WindowsAccountManager_EnumeratesRealMachineUsersWithValidSids()
    {
        var users = WindowsAccountManager.GetInteractiveLocalUsers();
        Assert.NotEmpty(users);
        Assert.All(users, u =>
        {
            Assert.False(string.IsNullOrWhiteSpace(u.Name));
            Assert.StartsWith("S-1-5-21-", u.Sid);
        });
    }

    [Fact]
    public void MainWindow_LoadsAccountsAndPersistsSelectedTargetUsersAcrossReloads()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ts_ui_test_" + Guid.NewGuid().ToString("N"));
        string origBaseDir = StateStore.BaseDir;
        Exception? threadEx = null;

        var sta = new Thread(() =>
        {
            try
            {
                StateStore.BaseDir = tempRoot;
                StateStore.EnsureDirectories();

                // 1. Open MainWindow with empty initial policy -> must populate real OS accounts
                var win1 = new TimeSprout.UI.MainWindow();
                Assert.NotEmpty(win1.AccountItems);

                // Explicitly select the first account and unselect others, add a rule, and save
                string chosenSid = win1.AccountItems[0].Sid;
                foreach (var a in win1.AccountItems)
                {
                    a.Selected = string.Equals(a.Sid, chosenSid, StringComparison.OrdinalIgnoreCase);
                }

                var savedPolicy = win1.BuildUpdatedPolicy();
                Assert.Single(savedPolicy.TargetUsers);
                Assert.Equal(chosenSid, savedPolicy.TargetUsers[0]);
                StateStore.SavePolicy(savedPolicy);

                // 2. Open a fresh MainWindow -> must restore the exact selected user SID!
                var win2 = new TimeSprout.UI.MainWindow();
                Assert.NotEmpty(win2.AccountItems);
                var selectedAfterReload = win2.AccountItems.Where(a => a.Selected).Select(a => a.Sid).ToList();
                Assert.Single(selectedAfterReload);
                Assert.Equal(chosenSid, selectedAfterReload[0]);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                StateStore.BaseDir = origBaseDir;
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        if (threadEx is not null)
        {
            throw new Exception("MainWindow STA UI test failed", threadEx);
        }
    }

    [Fact]
    public async Task LocalWebServer_AuthenticatedState_ReturnsAccountsAndPersistsTargetUsers()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ts_web_test_" + Guid.NewGuid().ToString("N"));
        string origBaseDir = StateStore.BaseDir;
        try
        {
            StateStore.BaseDir = tempRoot;
            StateStore.EnsureDirectories();

            var settings = new AgentSettings { LocalWebEnabled = true, LocalWebPort = 0 };
            StateStore.SetPin(settings, "246810");
            StateStore.SaveAgentSettings(settings);

            var engine = new EnforcerEngine(intervalSeconds: 5, quietMode: true);
            using var web = new LocalWebServer(engine, () => new List<RunningAppInfo>());
            web.Start(settings);

            var handler = new System.Net.Http.HttpClientHandler { UseCookies = true };
            using var http = new System.Net.Http.HttpClient(handler);
            string baseUrl = $"http://127.0.0.1:{web.BoundPort}";

            // 1. Login with PIN
            var loginResp = await http.PostAsync($"{baseUrl}/api/login",
                new System.Net.Http.StringContent("{\"pin\":\"246810\"}", System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(System.Net.HttpStatusCode.OK, loginResp.StatusCode);

            // 2. Fetch /api/state -> accounts must be non-empty!
            var stateJson = await http.GetStringAsync($"{baseUrl}/api/state");
            using var doc1 = System.Text.Json.JsonDocument.Parse(stateJson);
            var accountsEl = doc1.RootElement.GetProperty("accounts");
            Assert.True(accountsEl.GetArrayLength() > 0, "Expected /api/state to return at least 1 Windows user account");
            string firstSid = accountsEl[0].GetProperty("sid").GetString()!;

            // 3. Save policy with targetUsers = [firstSid]
            string postBody = System.Text.Json.JsonSerializer.Serialize(new PolicyConfig
            {
                Enabled = true,
                TargetUsers = new List<string> { firstSid },
                Rules = new List<AppRule>
                {
                    new() { AppName = "Edge", ProcessName = "msedge.exe", Enabled = true, WeekdaySchedule = "18:00-20:00", WeekendSchedule = "09:00-20:00" }
                }
            }, StateStore.JsonOptions);
            var saveResp = await http.PostAsync($"{baseUrl}/api/policy",
                new System.Net.Http.StringContent(postBody, System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(System.Net.HttpStatusCode.OK, saveResp.StatusCode);

            // 4. Reload /api/state -> targetUsers must still contain firstSid!
            var stateJson2 = await http.GetStringAsync($"{baseUrl}/api/state");
            using var doc2 = System.Text.Json.JsonDocument.Parse(stateJson2);
            var targetsEl = doc2.RootElement.GetProperty("policy").GetProperty("targetUsers");
            Assert.Equal(1, targetsEl.GetArrayLength());
            Assert.Equal(firstSid, targetsEl[0].GetString());
        }
        finally
        {
            StateStore.BaseDir = origBaseDir;
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
