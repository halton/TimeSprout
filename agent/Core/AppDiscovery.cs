using System.Diagnostics;
using System.Text.RegularExpressions;
using TimeSprout.Models;
using Microsoft.Win32;

namespace TimeSprout.Core;

public static partial class AppDiscovery
{
    public static readonly HashSet<string> ProtectedSystemExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "smss.exe", "csrss.exe", "wininit.exe", "services.exe", "lsass.exe",
        "svchost.exe", "fontdrvhost.exe", "winlogon.exe", "dwm.exe", "explorer.exe", "sihost.exe",
        "taskhostw.exe", "ctfmon.exe", "textinputhost.exe", "startmenuexperiencehost.exe",
        "searchhost.exe", "shellexperiencehost.exe", "systemsettings.exe", "conhost.exe",
        "dllhost.exe", "runtimebroker.exe", "applicationframehost.exe", "useroobebroker.exe",
        "lockapp.exe", "logonui.exe", "spoolsv.exe", "wpcmonsvc.exe", "wpcmon.exe", "msg.exe",
        "timesprout.exe"
    };

    [GeneratedRegex(@"^win32:([^_]+?\.exe)_", RegexOptions.IgnoreCase)]
    private static partial Regex AppInventoryKeyRegex();

    public static List<DiscoveredAppInfo> ScanInstalledApps()
    {
        var byExe = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan Windows Registry Uninstall entries (HKLM + Per-User hives if loaded)
        ScanUninstallRegistry(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", byExe);
        ScanUninstallRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", byExe);

        // 2. Scan Windows Parental Controls AppInventory (captures per-user used desktop apps)
        try
        {
            using var invRoot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Parental Controls\AppInventory");
            if (invRoot is not null)
            {
                foreach (var sidKeyName in invRoot.GetSubKeyNames())
                {
                    using var userKey = invRoot.OpenSubKey(sidKeyName);
                    if (userKey is null) continue;
                    foreach (var appKeyName in userKey.GetSubKeyNames())
                    {
                        var m = AppInventoryKeyRegex().Match(appKeyName);
                        if (!m.Success) continue;
                        string exe = m.Groups[1].Value.Replace('+', ' ').Trim().ToLowerInvariant();
                        if (ShouldIgnoreExecutable(exe)) continue;
                        if (!byExe.ContainsKey(exe))
                        {
                            byExe[exe] = Path.GetFileNameWithoutExtension(exe);
                        }
                    }
                }
            }
        }
        catch
        {
        }

        // 3. Scan Program Files & User AppData Local\Programs top-level executables for friendly FileDescription
        var candidateDirs = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };
        try
        {
            var usersRoot = @"C:\Users";
            if (Directory.Exists(usersRoot))
            {
                foreach (var userDir in Directory.GetDirectories(usersRoot))
                {
                    var localProgs = Path.Combine(userDir, @"AppData\Local\Programs");
                    if (Directory.Exists(localProgs)) candidateDirs.Add(localProgs);
                }
            }
        }
        catch
        {
        }

        foreach (var root in candidateDirs.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)))
        {
            try
            {
                foreach (var appSubDir in Directory.GetDirectories(root))
                {
                    ScanDirectoryTopExecutables(appSubDir, byExe, depth: 1);
                }
            }
            catch
            {
            }
        }

        return byExe
            .Select(kv => new DiscoveredAppInfo { Exe = kv.Key, Name = kv.Value })
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void ScanDirectoryTopExecutables(string dir, Dictionary<string, string> byExe, int depth)
    {
        if (depth < 0) return;
        try
        {
            foreach (var exePath in Directory.GetFiles(dir, "*.exe"))
            {
                string exe = Path.GetFileName(exePath).ToLowerInvariant();
                if (ShouldIgnoreExecutable(exe)) continue;
                string friendly = Path.GetFileNameWithoutExtension(exePath);
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrWhiteSpace(info.FileDescription))
                    {
                        friendly = info.FileDescription.Trim();
                    }
                }
                catch
                {
                }
                byExe[exe] = friendly;
            }

            if (depth > 0)
            {
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    ScanDirectoryTopExecutables(sub, byExe, depth - 1);
                }
            }
        }
        catch
        {
        }
    }

    private static void ScanUninstallRegistry(RegistryKey hive, string subKeyPath, Dictionary<string, string> byExe)
    {
        try
        {
            using var root = hive.OpenSubKey(subKeyPath);
            if (root is null) return;
            foreach (var name in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(name);
                if (sub is null) continue;
                var displayName = sub.GetValue("DisplayName") as string;
                var displayIcon = sub.GetValue("DisplayIcon") as string;
                if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(displayIcon)) continue;

                string iconPath = displayIcon.Split(',')[0].Trim().Trim('"');
                if (!iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                string exe = Path.GetFileName(iconPath).ToLowerInvariant();
                if (ShouldIgnoreExecutable(exe)) continue;
                byExe[exe] = displayName.Trim();
            }
        }
        catch
        {
        }
    }

    public static bool ShouldIgnoreExecutable(string exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return true;
        if (ProtectedSystemExecutables.Contains(exeName)) return true;
        string lower = exeName.ToLowerInvariant();
        if (lower is "dotnet.exe" or "createdump.exe" or "git.exe" or "git-bash.exe" or "git-cmd.exe"
            or "scalar.exe" or "node.exe" or "gh.exe" or "wsl.exe" or "cmd.exe" or "powershell.exe" or "pwsh.exe")
        {
            return true;
        }
        return lower.Contains("uninst", StringComparison.Ordinal)
            || lower.Contains("卸载", StringComparison.Ordinal)
            || lower.Contains("setup", StringComparison.Ordinal)
            || lower.Contains("installer", StringComparison.Ordinal)
            || lower.Contains("updater", StringComparison.Ordinal)
            || lower.Contains("update", StringComparison.Ordinal)
            || lower.Contains("helper", StringComparison.Ordinal)
            || lower.Contains("crashpad", StringComparison.Ordinal);
    }
}
