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
        var byExe = new Dictionary<string, (string Name, bool IsGui)>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan Windows Registry Uninstall entries (HKLM + WOW6432Node)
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
                            byExe[exe] = (Path.GetFileNameWithoutExtension(exe), true);
                        }
                    }
                }
            }
        }
        catch
        {
        }

        // 3. Scan Program Files & User AppData Local\Programs top-level executables for friendly FileDescription & exact PE Subsystem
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
                    var localApps = Path.Combine(userDir, @"AppData\Local");
                    foreach (var knownSub in new[] { "Doubao", "Feishu" })
                    {
                        var kp = Path.Combine(localApps, knownSub);
                        if (Directory.Exists(kp)) candidateDirs.Add(kp);
                    }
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
                ScanDirectoryTopExecutables(root, byExe, depth: 2);
            }
            catch
            {
            }
        }

        return byExe
            .Select(kv => new DiscoveredAppInfo { Exe = kv.Key, Name = kv.Value.Name, IsGui = kv.Value.IsGui })
            .OrderByDescending(a => a.IsGui)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Reads the Windows PE Optional Header Subsystem field (2 = WINDOWS_GUI, 3 = WINDOWS_CUI).
    /// </summary>
    public static bool IsExecutableGuiSubsystem(string exePath)
    {
        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 0x100) return false;
            Span<byte> buf = stackalloc byte[1024];
            int read = fs.Read(buf);
            if (read < 0x40 || buf[0] != 'M' || buf[1] != 'Z') return false;

            int peOffset = BitConverter.ToInt32(buf[0x3C..0x40]);
            int subsystemOffset = peOffset + 24 + 68;
            if (peOffset < 0 || subsystemOffset + 2 > read)
            {
                if (peOffset < 0 || subsystemOffset + 2 > fs.Length) return false;
                fs.Position = peOffset;
                Span<byte> headerBuf = stackalloc byte[128];
                if (fs.Read(headerBuf) < 94) return false;
                if (headerBuf[0] != 'P' || headerBuf[1] != 'E' || headerBuf[2] != 0 || headerBuf[3] != 0) return false;
                ushort subsysFar = BitConverter.ToUInt16(headerBuf[92..94]);
                return subsysFar == 2;
            }

            if (buf[peOffset] != 'P' || buf[peOffset + 1] != 'E' || buf[peOffset + 2] != 0 || buf[peOffset + 3] != 0)
            {
                return false;
            }

            ushort subsystem = BitConverter.ToUInt16(buf[subsystemOffset..(subsystemOffset + 2)]);
            return subsystem == 2; // IMAGE_SUBSYSTEM_WINDOWS_GUI = 2
        }
        catch
        {
            return true;
        }
    }

    private static void ScanDirectoryTopExecutables(string dir, Dictionary<string, (string Name, bool IsGui)> byExe, int depth)
    {
        if (depth < 0) return;
        try
        {
            foreach (var exePath in Directory.GetFiles(dir, "*.exe"))
            {
                string exe = Path.GetFileName(exePath).ToLowerInvariant();
                if (ShouldIgnoreExecutable(exe)) continue;
                bool isGui = IsExecutableGuiSubsystem(exePath);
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
                byExe[exe] = (friendly, isGui);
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

    private static void ScanUninstallRegistry(RegistryKey hive, string subKeyPath, Dictionary<string, (string Name, bool IsGui)> byExe)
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
                bool isGui = !File.Exists(iconPath) || IsExecutableGuiSubsystem(iconPath);
                byExe[exe] = (displayName.Trim(), isGui);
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
        return lower.Contains("uninst", StringComparison.Ordinal)
            || lower.Contains("卸载", StringComparison.Ordinal)
            || lower.Contains("setup", StringComparison.Ordinal)
            || lower.Contains("installer", StringComparison.Ordinal)
            || lower.Contains("updater", StringComparison.Ordinal)
            || lower.Contains("crashpad", StringComparison.Ordinal);
    }
}
