using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TimeSprout.Models;

namespace TimeSprout.Core;

public static class StateStore
{
    public static string BaseDir { get; set; } = @"C:\ProgramData\TimeSprout";
    public static string DataDir => Path.Combine(BaseDir, "data");
    public static string AgentSettingsPath => Path.Combine(DataDir, "agent.json");
    public static string PolicyPath => Path.Combine(DataDir, "policy.json");
    public static string UsagePath => Path.Combine(DataDir, "usage.json");
    public static string LogPath => Path.Combine(DataDir, "logs", "enforcer.log");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly object FileLock = new();

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(BaseDir);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(Path.Combine(DataDir, "logs"));

        // Migrate root-level data files into protected DataDir if present
        foreach (var fileName in new[] { "agent.json", "policy.json", "usage.json" })
        {
            string oldFile = Path.Combine(BaseDir, fileName);
            string newFile = Path.Combine(DataDir, fileName);
            if (File.Exists(oldFile))
            {
                try
                {
                    if (!File.Exists(newFile)) File.Move(oldFile, newFile);
                    else File.Delete(oldFile);
                }
                catch { }
            }
        }

        string oldLogDir = Path.Combine(BaseDir, "logs");
        if (Directory.Exists(oldLogDir))
        {
            try
            {
                string oldLog = Path.Combine(oldLogDir, "enforcer.log");
                if (File.Exists(oldLog) && !File.Exists(LogPath))
                {
                    File.Move(oldLog, LogPath);
                }
                Directory.Delete(oldLogDir, recursive: true);
            }
            catch { }
        }
    }

    public static AgentSettings LoadAgentSettings()
    {
        return ReadJson<AgentSettings>(AgentSettingsPath) ?? new AgentSettings();
    }

    public static void SaveAgentSettings(AgentSettings settings)
    {
        WriteJsonAtomic(AgentSettingsPath, settings);
    }

    public static PolicyConfig LoadPolicy()
    {
        var policy = ReadJson<PolicyConfig>(PolicyPath);
        if (policy is not null) return policy;

        // Migrate legacy C:\ProgramData\AppTimeManager\config.json if present
        var legacyPath = @"C:\ProgramData\AppTimeManager\config.json";
        if (File.Exists(legacyPath))
        {
            var migrated = ReadJson<PolicyConfig>(legacyPath);
            if (migrated is not null)
            {
                if (migrated.Version <= 0) migrated.Version = 1;
                SavePolicy(migrated);
                return migrated;
            }
        }

        return new PolicyConfig();
    }

    public static void SavePolicy(PolicyConfig policy)
    {
        WriteJsonAtomic(PolicyPath, policy);
    }

    public static UsageState LoadUsage(string todayDate)
    {
        var u = ReadJson<UsageState>(UsagePath);
        if (u is null || !string.Equals(u.Date, todayDate, StringComparison.Ordinal))
        {
            return new UsageState { Date = todayDate };
        }
        return u;
    }

    public static void SaveUsage(UsageState usage)
    {
        WriteJsonAtomic(UsagePath, usage);
    }

    public static void AppendLog(string message)
    {
        try
        {
            lock (FileLock)
            {
                EnsureDirectories();
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                {
                    File.Move(LogPath, LogPath + ".old", overwrite: true);
                }
                File.AppendAllText(LogPath, line, new UTF8Encoding(false));
            }
        }
        catch
        {
        }
    }

    public static List<string> ReadRecentLogs(int maxLines = 80)
    {
        try
        {
            lock (FileLock)
            {
                if (!File.Exists(LogPath)) return new List<string>();
                var lines = File.ReadAllLines(LogPath, Encoding.UTF8);
                return lines.TakeLast(maxLines).Reverse().ToList();
            }
        }
        catch
        {
            return new List<string>();
        }
    }

    public static void SetPin(AgentSettings settings, string plainPin)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(plainPin), salt, 100_000, HashAlgorithmName.SHA256, 32);
        settings.LocalWebPinSalt = Convert.ToBase64String(salt);
        settings.LocalWebPinHash = Convert.ToBase64String(hash);
    }

    public static bool VerifyPin(AgentSettings settings, string candidatePin)
    {
        if (string.IsNullOrEmpty(settings.LocalWebPinSalt) || string.IsNullOrEmpty(settings.LocalWebPinHash))
        {
            return false;
        }
        try
        {
            byte[] salt = Convert.FromBase64String(settings.LocalWebPinSalt);
            byte[] expected = Convert.FromBase64String(settings.LocalWebPinHash);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(candidatePin ?? ""), salt, 100_000, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch
        {
            return false;
        }
    }

    public static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            lock (FileLock)
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return null;
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
        }
        catch
        {
            return null;
        }
    }

    public static void WriteJsonAtomic<T>(string path, T value)
    {
        lock (FileLock)
        {
            EnsureDirectories();
            string tmp = path + ".tmp";
            string json = JsonSerializer.Serialize(value, JsonOptions);
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
    }
}
