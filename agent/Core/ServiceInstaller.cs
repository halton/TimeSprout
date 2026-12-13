using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace TimeSprout.Core;

public static class ServiceInstaller
{
    public const string TaskName = "TimeSprout-Agent";
    public const string LegacyTaskName = "AppTimeManager-Enforcer";

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static void InstallAndStartService(string? serverUrl = null, string? apiToken = null, string? deviceId = null, string? webPin = null)
    {
        StateStore.EnsureDirectories();
        LockDownDirectoryAcl(StateStore.BaseDir);

        // Migrate policy before stopping legacy service
        var policy = StateStore.LoadPolicy();
        if (policy.Rules.Count == 0)
        {
            SeedDefaultDiscoveredRules(policy);
        }
        StateStore.SavePolicy(policy);

        var settings = StateStore.LoadAgentSettings();
        if (!string.IsNullOrWhiteSpace(serverUrl)) settings.CloudServerUrl = serverUrl.Trim();
        if (!string.IsNullOrWhiteSpace(apiToken)) settings.CloudApiToken = apiToken.Trim();
        if (!string.IsNullOrWhiteSpace(deviceId)) settings.DeviceId = deviceId.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(webPin)) StateStore.SetPin(settings, webPin.Trim());
        StateStore.SaveAgentSettings(settings);

        // Save non-sensitive public endpoint hint so non-elevated WebView2 GUI shell knows custom Cloud URL / local port
        StateStore.WriteJsonAtomic(Path.Combine(StateStore.BaseDir, "public_info.json"), new
        {
            cloudServerUrl = settings.CloudServerUrl,
            localWebPort = settings.LocalWebPort
        });

        // Copy current executable into C:\ProgramData\TimeSprout\TimeSprout.exe if running from elsewhere
        string currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        string targetExe = Path.Combine(StateStore.BaseDir, "TimeSprout.exe");

        StopTaskAndProcesses(LegacyTaskName, deleteTask: true);
        RunProcessSilent("sc.exe", $"stop {NativeServiceHost.ServiceName}");
        StopTaskAndProcesses(TaskName, deleteTask: true);

        if (!string.IsNullOrEmpty(currentExe) &&
            !string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase))
        {
            CopyWithRetry(currentExe, targetExe);
            string? srcDir = Path.GetDirectoryName(currentExe);
            if (!string.IsNullOrEmpty(srcDir))
            {
                foreach (var ext in new[] { "*.dll", "*.runtimeconfig.json", "*.deps.json" })
                {
                    foreach (var companion in Directory.GetFiles(srcDir, ext))
                    {
                        CopyWithRetry(companion, Path.Combine(StateStore.BaseDir, Path.GetFileName(companion)));
                    }
                }

                // Also copy runtimes\ native loader folder (e.g. WebView2Loader.dll) when present
                string srcRuntimes = Path.Combine(srcDir, "runtimes");
                if (Directory.Exists(srcRuntimes))
                {
                    CopyDirectoryRecursive(srcRuntimes, Path.Combine(StateStore.BaseDir, "runtimes"));
                }
            }
        }

        // Ensure newly copied/overwritten binaries inherit BaseDir ReadAndExecute ACL
        LockDownDirectoryAcl(StateStore.BaseDir);

        // Ensure Windows Parental Controls service (WpcMonSvc) is set to Automatic as well
        RunProcessSilent("sc.exe", "config WpcMonSvc start= auto");
        RunProcessSilent("sc.exe", "start WpcMonSvc");

        // Register & start native Windows Service (runs as LocalSystem regardless of battery/session state)
        string binPathArg = $"\\\"{targetExe}\\\" --service";
        RunProcessSilent("sc.exe", $"create {NativeServiceHost.ServiceName} binPath= \"{binPathArg}\" DisplayName= \"时光芽 TimeSprout 健康用网守护服务\" start= auto");
        RunProcessSilent("sc.exe", $"config {NativeServiceHost.ServiceName} binPath= \"{binPathArg}\" start= auto");
        RunProcessSilent("sc.exe", $"description {NativeServiceHost.ServiceName} \"守护儿童健康用网与时间，支持跨 Windows 登录账户及云端 MSA 网页控制\"");
        RunProcessSilent("sc.exe", $"failure {NativeServiceHost.ServiceName} reset= 60 actions= restart/5000/restart/5000/restart/5000");
        RunProcessSilent("sc.exe", $"start {NativeServiceHost.ServiceName}");

        CreateDesktopShortcut(targetExe);
    }

    public static void UninstallService()
    {
        StopTaskAndProcesses(TaskName, deleteTask: true);
        RunProcessSilent("sc.exe", $"stop {NativeServiceHost.ServiceName}");
        RunProcessSilent("sc.exe", $"delete {NativeServiceHost.ServiceName}");
    }

    public static string GetServiceStatusSummary()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"query {NativeServiceHost.ServiceName}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return "未知";
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            if (p.ExitCode != 0) return "未安装后台服务";
            return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase)
                ? "系统服务运行中 (LocalSystem 跨账户生效)"
                : "系统服务已安装 (当前未运行)";
        }
        catch
        {
            return "未安装后台服务";
        }
    }

    private static void SeedDefaultDiscoveredRules(Models.PolicyConfig policy)
    {
        var users = WindowsAccountManager.GetInteractiveLocalUsers();
        foreach (var u in users.Where(x => !x.IsAdmin))
        {
            policy.TargetUsers.Add(u.Sid);
        }

        foreach (var app in AppDiscovery.ScanInstalledApps().Take(15))
        {
            policy.Rules.Add(new Models.AppRule
            {
                AppName = app.Name,
                ProcessName = app.Exe,
                Enabled = false,
                WeekdaySchedule = "18:00-20:30",
                WeekendSchedule = "09:00-11:30, 15:00-20:30",
                DailyLimitMinutes = 0
            });
        }
    }

    private static void LockDownDirectoryAcl(string dirPath)
    {
        var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var sysSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        // 1. Executable directory: allow Users ReadAndExecute so non-elevated Explorer can launch shortcut & trigger UAC elevation
        var baseDirInfo = new DirectoryInfo(dirPath);
        var baseSec = new DirectorySecurity();
        baseSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        baseSec.AddAccessRule(new FileSystemAccessRule(sysSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        baseSec.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        baseSec.AddAccessRule(new FileSystemAccessRule(usersSid, FileSystemRights.ReadAndExecute, flags, PropagationFlags.None, AccessControlType.Allow));
        baseDirInfo.SetAccessControl(baseSec);

        foreach (var file in baseDirInfo.GetFiles())
        {
            try
            {
                var fSec = file.GetAccessControl();
                fSec.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                file.SetAccessControl(fSec);
            }
            catch { }
        }

        string runtimesDir = Path.Combine(dirPath, "runtimes");
        if (Directory.Exists(runtimesDir))
        {
            foreach (var rf in Directory.GetFiles(runtimesDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var fi = new FileInfo(rf);
                    var fSec = fi.GetAccessControl();
                    fSec.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                    fi.SetAccessControl(fSec);
                }
                catch { }
            }
        }

        // 2. Sensitive data subdirectory (tokens, PIN hash, policy, logs): strictly SYSTEM + Administrators ONLY
        Directory.CreateDirectory(StateStore.DataDir);
        var dataDirInfo = new DirectoryInfo(StateStore.DataDir);
        var dataSec = new DirectorySecurity();
        dataSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        dataSec.AddAccessRule(new FileSystemAccessRule(sysSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        dataSec.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        dataDirInfo.SetAccessControl(dataSec);
    }

    private static void StopTaskAndProcesses(string taskName, bool deleteTask)
    {
        RunProcessSilent("schtasks.exe", $"/Change /TN \"{taskName}\" /Disable");
        RunProcessSilent("schtasks.exe", $"/End /TN \"{taskName}\"");
        if (deleteTask)
        {
            RunProcessSilent("schtasks.exe", $"/Delete /TN \"{taskName}\" /F");
        }

        if (string.Equals(taskName, TaskName, StringComparison.OrdinalIgnoreCase))
        {
            int selfPid = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("TimeSprout"))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id != selfPid)
                        {
                            p.Kill(entireProcessTree: false);
                            p.WaitForExit(5000);
                        }
                    }
                    catch { }
                }
            }
        }
    }

    private static void CopyWithRetry(string sourcePath, string destPath)
    {
        for (int attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                File.Copy(sourcePath, destPath, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(500);
            }
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            CopyWithRetry(file, Path.Combine(targetDir, Path.GetFileName(file)));
        }
        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            CopyDirectoryRecursive(sub, Path.Combine(targetDir, Path.GetFileName(sub)));
        }
    }

    private static void CreateDesktopShortcut(string targetExe)
    {
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            foreach (var folder in new[] { desktop, startMenu }.Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f)))
            {
                string oldLnk = Path.Combine(folder, "应用可用时段管理.lnk");
                if (File.Exists(oldLnk))
                {
                    try { File.Delete(oldLnk); } catch { }
                }
                string lnk = Path.Combine(folder, "时光芽 TimeSprout.lnk");
                string ps = $@"
$s = (New-Object -ComObject WScript.Shell).CreateShortcut('{lnk.Replace("'", "''")}')
$s.TargetPath = '{targetExe.Replace("'", "''")}'
$s.WorkingDirectory = '{StateStore.BaseDir.Replace("'", "''")}'
$s.IconLocation = 'C:\Windows\System32\shell32.dll,265'
$s.Description = '时光芽 TimeSprout — 儿童健康用网与时间守护（WebView2 控制台）'
$s.Save()
";
                RunPowerShellEncoded(ps);
            }
        }
        catch
        {
        }
    }

    private static void RunPowerShellEncoded(string script)
    {
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        RunProcessSilent("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}");
    }

    private static void RunProcessSilent(string fileName, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false
            });
            p?.WaitForExit(10_000);
        }
        catch
        {
        }
    }
}
