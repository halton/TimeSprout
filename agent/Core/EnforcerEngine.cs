using System.Diagnostics;
using TimeSprout.Models;

namespace TimeSprout.Core;

public sealed class EnforcerEngine
{
    private readonly Dictionary<string, DateTime> _notifyCooldown = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _intervalSeconds;
    private readonly bool _quietMode;

    public EnforcerEngine(int intervalSeconds = 5, bool quietMode = false)
    {
        _intervalSeconds = Math.Max(1, intervalSeconds);
        _quietMode = quietMode;
    }

    public List<RunningAppInfo> RunEnforcementTick(PolicyConfig policy, Dictionary<string, string>? sidToUserName = null)
    {
        var now = DateTime.Now;
        var utcNow = DateTimeOffset.UtcNow;
        string todayStr = now.ToString("yyyy-MM-dd");

        var targetSids = new HashSet<string>(policy.TargetUsers ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        var exeToRule = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);

        if (policy.Enabled && policy.Rules is not null)
        {
            foreach (var rule in policy.Rules)
            {
                if (!rule.Enabled) continue;
                foreach (var exe in ScheduleEvaluator.ExpandExecutableNames(rule.ProcessName))
                {
                    if (!AppDiscovery.ProtectedSystemExecutables.Contains(exe))
                    {
                        exeToRule[exe] = rule;
                    }
                }
            }
        }

        var usage = StateStore.LoadUsage(todayStr);
        bool usageDirty = false;
        var countedThisTick = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runningManagedApps = new List<RunningAppInfo>();
        int myPid = Environment.ProcessId;

        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    if (proc.Id <= 4 || proc.Id == myPid) continue;
                    string exeName = (proc.ProcessName + ".exe").ToLowerInvariant();
                    if (AppDiscovery.ProtectedSystemExecutables.Contains(exeName)) continue;

                    string? ownerSid = ProcessNative.GetProcessOwnerSid(proc.Id);
                    if (string.IsNullOrEmpty(ownerSid) || !targetSids.Contains(ownerSid)) continue;

                    string userName = sidToUserName is not null && sidToUserName.TryGetValue(ownerSid, out var un) ? un : ownerSid;
                    string title = "";
                    bool hasWindow = false;
                    try
                    {
                        title = proc.MainWindowTitle ?? "";
                        hasWindow = proc.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(title);
                    }
                    catch { }

                    runningManagedApps.Add(new RunningAppInfo
                    {
                        Pid = proc.Id,
                        Exe = exeName,
                        Title = title,
                        IsGui = hasWindow,
                        UserSid = ownerSid,
                        UserName = userName
                    });

                    if (!policy.Enabled || !exeToRule.TryGetValue(exeName, out var rule))
                    {
                        continue;
                    }

                    string ruleKey = rule.ProcessName.Trim().ToLowerInvariant();
                    if (!usage.Users.TryGetValue(ownerSid, out var userUsage))
                    {
                        userUsage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        usage.Users[ownerSid] = userUsage;
                    }

                    int usedSec = userUsage.TryGetValue(ruleKey, out int val) ? val : 0;
                    var decision = ScheduleEvaluator.Evaluate(rule, now, utcNow, usedSec);

                    if (!decision.Allowed)
                    {
                        int sessionId = proc.SessionId;
                        proc.Kill(entireProcessTree: false);
                        StateStore.AppendLog($"已拦截: 用户={userName} ({ownerSid}) 应用={rule.AppName} ({exeName}, PID={proc.Id}) 原因={decision.Reason}");
                        NotifySessionIfNeeded(sessionId, ownerSid, ruleKey, rule.AppName, decision.Reason, now);
                    }
                    else
                    {
                        string tickKey = $"{ownerSid}|{ruleKey}";
                        if (countedThisTick.Add(tickKey))
                        {
                            userUsage[ruleKey] = usedSec + _intervalSeconds;
                            usageDirty = true;
                        }
                    }
                }
                catch
                {
                    // Process may have exited mid-check
                }
            }
        }

        if (usageDirty)
        {
            StateStore.SaveUsage(usage);
        }

        return runningManagedApps;
    }

    public void ExecuteRemoteCommands(IEnumerable<RemoteCommand> commands, List<string> ackedIds)
    {
        foreach (var cmd in commands)
        {
            if (string.IsNullOrWhiteSpace(cmd.Id)) continue;
            try
            {
                switch (cmd.Type?.ToLowerInvariant())
                {
                    case "kill_process":
                        HandleKillProcessCommand(cmd);
                        break;
                    case "reset_usage":
                        HandleResetUsageCommand(cmd);
                        break;
                    case "set_account_role":
                        HandleSetAccountRoleCommand(cmd);
                        break;
                }
            }
            catch (Exception ex)
            {
                StateStore.AppendLog($"远程指令执行异常 ({cmd.Type}): {ex.Message}");
            }
            finally
            {
                ackedIds.Add(cmd.Id);
            }
        }
    }

    private void HandleKillProcessCommand(RemoteCommand cmd)
    {
        cmd.Payload.TryGetValue("processName", out var targetExe);
        cmd.Payload.TryGetValue("pid", out var pidStr);
        int.TryParse(pidStr, out int targetPid);

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    string exe = (p.ProcessName + ".exe").ToLowerInvariant();
                    if (AppDiscovery.ProtectedSystemExecutables.Contains(exe)) continue;
                    bool match = (targetPid > 0 && p.Id == targetPid) ||
                                 (!string.IsNullOrWhiteSpace(targetExe) && string.Equals(exe, targetExe.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (match)
                    {
                        int sess = p.SessionId;
                        p.Kill(entireProcessTree: false);
                        StateStore.AppendLog($"远程关闭进程: {exe} (PID={p.Id})");
                        if (!_quietMode && sess > 0)
                        {
                            SendSessionToast(sess, $"【远程管控】应用「{exe}」已被家长远程关闭。");
                        }
                    }
                }
                catch
                {
                }
            }
        }
    }

    private static void HandleResetUsageCommand(RemoteCommand cmd)
    {
        string today = DateTime.Now.ToString("yyyy-MM-dd");
        if (cmd.Payload.TryGetValue("processName", out var procName) && !string.IsNullOrWhiteSpace(procName))
        {
            var usage = StateStore.LoadUsage(today);
            string key = procName.Trim().ToLowerInvariant();
            foreach (var u in usage.Users.Values)
            {
                u.Remove(key);
            }
            StateStore.SaveUsage(usage);
            StateStore.AppendLog($"已重置应用「{key}」的今日累计时长");
        }
        else
        {
            StateStore.SaveUsage(new UsageState { Date = today });
            StateStore.AppendLog("已清零所有应用的今日累计使用时长");
        }
    }

    private static void HandleSetAccountRoleCommand(RemoteCommand cmd)
    {
        if (!cmd.Payload.TryGetValue("userSid", out var sid) || string.IsNullOrWhiteSpace(sid)) return;
        bool makeStd = !cmd.Payload.TryGetValue("makeStandardUser", out var stdStr) ||
                       !bool.TryParse(stdStr, out bool parsed) || parsed;
        var res = WindowsAccountManager.SetAccountStandardOrAdmin(sid, makeStd);
        StateStore.AppendLog($"远程账户权限调整: {res.Message}");
    }

    private void NotifySessionIfNeeded(int sessionId, string ownerSid, string ruleKey, string appName, string reason, DateTime now)
    {
        if (_quietMode || sessionId <= 0) return;
        string key = $"{ownerSid}|{ruleKey}";
        if (_notifyCooldown.TryGetValue(key, out var last) && (now - last).TotalSeconds < 60)
        {
            return;
        }
        _notifyCooldown[key] = now;
        SendSessionToast(sessionId, $"【🌱 时光芽温馨提醒】「{appName}」休息时间到啦：{reason}。起来远眺放松一下眼睛吧！");
    }

    private static void SendSessionToast(int sessionId, string message)
    {
        try
        {
            string msgExe = Path.Combine(Environment.SystemDirectory, "msg.exe");
            if (!File.Exists(msgExe)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = msgExe,
                Arguments = $"{sessionId} /TIME:15 \"{message.Replace("\"", "'")}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch
        {
        }
    }
}
