using System.Diagnostics;
using System.Runtime.CompilerServices;
using TimeSprout.Core;
using TimeSprout.Models;

namespace TimeSprout;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var argList = args.ToList();
        string? customBaseDir = GetOptionValue(argList, "--base-dir");
        if (!string.IsNullOrWhiteSpace(customBaseDir))
        {
            StateStore.BaseDir = customBaseDir;
        }

        if (argList.Contains("--version", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0");
            return 0;
        }

        if (argList.Contains("--status", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(ServiceInstaller.GetServiceStatusSummary());
            return 0;
        }

        if (argList.Contains("--run-once", StringComparer.OrdinalIgnoreCase))
        {
            bool quiet = argList.Contains("--quiet", StringComparer.OrdinalIgnoreCase);
            var engine = new EnforcerEngine(intervalSeconds: 5, quietMode: quiet);
            var policy = StateStore.LoadPolicy();
            engine.RunEnforcementTick(policy);
            return 0;
        }

        if (argList.Contains("--install", StringComparer.OrdinalIgnoreCase))
        {
            if (!EnsureElevatedOrRelaunch(args)) return 0;
            ServiceInstaller.InstallAndStartService(
                serverUrl: GetOptionValue(argList, "--server"),
                apiToken: GetOptionValue(argList, "--token"),
                deviceId: GetOptionValue(argList, "--device-id"),
                webPin: GetOptionValue(argList, "--pin"));
            Console.WriteLine("INSTALLED_AND_STARTED_OK");
            return 0;
        }

        if (argList.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
        {
            if (!EnsureElevatedOrRelaunch(args)) return 0;
            ServiceInstaller.UninstallService();
            Console.WriteLine("UNINSTALLED_OK");
            return 0;
        }

        string? captureTarget = GetOptionValue(argList, "--capture-helper");
        if (!string.IsNullOrWhiteSpace(captureTarget))
        {
            return ScreenCapturer.CaptureInteractiveDesktopToFile(captureTarget);
        }

        if (argList.Contains("--service", StringComparer.OrdinalIgnoreCase))
        {
            NativeServiceHost.Run(RunDaemonAsync);
            return 0;
        }

        if (argList.Contains("--daemon", StringComparer.OrdinalIgnoreCase))
        {
            RunDaemonAsync(CancellationToken.None).GetAwaiter().GetResult();
            return 0;
        }

        // Default interactive mode without arguments: launch native WebView2 Desktop Shell
        LaunchWebViewDesktopApp();
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LaunchWebViewDesktopApp()
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        System.Windows.Forms.Application.Run(new TimeSprout.UI.WebViewShellForm());
    }

    private static async Task RunDaemonAsync(CancellationToken ct = default)
    {
        StateStore.EnsureDirectories();
        StateStore.AppendLog($"时光芽 TimeSprout 守护服务已启动 (PID={Environment.ProcessId})");

        var enforcer = new EnforcerEngine(intervalSeconds: 5, quietMode: false);
        List<RunningAppInfo> latestRunning = new();
        object runningLock = new();

        var initialSettings = StateStore.LoadAgentSettings();
        using var localWeb = new LocalWebServer(enforcer, () =>
        {
            lock (runningLock) return latestRunning.ToList();
        });
        localWeb.Start(initialSettings);

        using var cloudClient = new CloudSyncClient();
        DateTime lastCloudSync = DateTime.MinValue;
        Dictionary<string, string> sidToName = new(StringComparer.OrdinalIgnoreCase);
        DateTime lastAccountRefresh = DateTime.MinValue;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if ((DateTime.UtcNow - lastAccountRefresh).TotalMinutes >= 2)
                {
                    sidToName = WindowsAccountManager.GetInteractiveLocalUsers()
                        .ToDictionary(u => u.Sid, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Name : $"{u.Name}({u.FullName})", StringComparer.OrdinalIgnoreCase);
                    lastAccountRefresh = DateTime.UtcNow;
                }

                var policy = StateStore.LoadPolicy();
                var running = enforcer.RunEnforcementTick(policy, sidToName);
                lock (runningLock)
                {
                    latestRunning = running;
                }

                var settings = StateStore.LoadAgentSettings();
                int syncEvery = Math.Clamp(settings.SyncIntervalSeconds, 5, 120);
                if ((DateTime.UtcNow - lastCloudSync).TotalSeconds >= syncEvery)
                {
                    await cloudClient.SyncOnceAsync(settings, enforcer, running, ct);
                    lastCloudSync = DateTime.UtcNow;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                StateStore.AppendLog($"守护循环异常: {ex.Message}");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private static bool EnsureElevatedOrRelaunch(string[] args)
    {
        if (ServiceInstaller.IsAdministrator()) return true;
        string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        string quotedArgs = string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            Arguments = quotedArgs,
            UseShellExecute = true,
            Verb = "runas"
        });
        return false;
    }

    private static string? GetOptionValue(List<string> args, string flag)
    {
        int idx = args.FindIndex(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0 && idx + 1 < args.Count)
        {
            return args[idx + 1];
        }
        return null;
    }
}
