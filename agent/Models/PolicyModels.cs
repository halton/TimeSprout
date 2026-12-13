using System.Text.Json.Serialization;

namespace TimeSprout.Models;

public sealed class AgentSettings
{
    public string DeviceId { get; set; } = Environment.MachineName.ToLowerInvariant();
    public string CloudServerUrl { get; set; } = "";
    public string CloudApiToken { get; set; } = "";
    public int SyncIntervalSeconds { get; set; } = 5;
    public bool LocalWebEnabled { get; set; } = true;
    public bool LocalWebAllowLan { get; set; } = false;
    public int LocalWebPort { get; set; } = 8765;
    public string LocalWebPinSalt { get; set; } = "";
    public string LocalWebPinHash { get; set; } = "";
}

public sealed class PolicyConfig
{
    public long Version { get; set; } = 1;
    public string UpdatedAt { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    public bool Enabled { get; set; } = true;
    public List<string> TargetUsers { get; set; } = new();
    public List<AppRule> Rules { get; set; } = new();
}

public sealed class AppRule
{
    public string AppName { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public bool IsGui { get; set; } = true;
    public bool Enabled { get; set; }
    public string WeekdaySchedule { get; set; } = "18:00-20:30";
    public string WeekendSchedule { get; set; } = "09:00-20:30";
    public int DailyLimitMinutes { get; set; }
    public int BonusMinutesToday { get; set; }
    public string BonusDate { get; set; } = "";
    public string? AllowUntilUtc { get; set; }
}

public sealed class UsageState
{
    public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");
    public Dictionary<string, Dictionary<string, int>> Users { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WindowsUserInfo
{
    public string Sid { get; set; } = "";
    public string Name { get; set; } = "";
    public string FullName { get; set; } = "";
    public bool IsAdmin { get; set; }
}

public sealed class DiscoveredAppInfo
{
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public bool IsGui { get; set; } = true;
}

public sealed class RunningAppInfo
{
    public int Pid { get; set; }
    public string Exe { get; set; } = "";
    public string Title { get; set; } = "";
    public bool IsGui { get; set; } = true;
    public string UserSid { get; set; } = "";
    public string UserName { get; set; } = "";
}

public sealed class RemoteCommand
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public Dictionary<string, string> Payload { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string CreatedAt { get; set; } = "";
}

public sealed class AgentSyncRequest
{
    public string DeviceId { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string AgentVersion { get; set; } = "1.0.0";
    public string LocalTime { get; set; } = "";
    public string LocalDate { get; set; } = "";
    public long KnownPolicyVersion { get; set; }
    public List<string> AckedCommandIds { get; set; } = new();
    public PolicyConfig? InitialPolicy { get; set; }
    public List<WindowsUserInfo> Accounts { get; set; } = new();
    public List<DiscoveredAppInfo> DiscoveredApps { get; set; } = new();
    public List<RunningAppInfo> RunningApps { get; set; } = new();
    public Dictionary<string, Dictionary<string, int>> UsageTodaySeconds { get; set; } = new();
    public List<string> RecentLogs { get; set; } = new();
}

public sealed class AgentSyncResponse
{
    public bool Ok { get; set; }
    public string ServerTime { get; set; } = "";
    public bool PolicyUpdated { get; set; }
    public PolicyConfig? Policy { get; set; }
    public List<RemoteCommand> Commands { get; set; } = new();
}

public sealed class ScreenshotPayload
{
    public bool Ok { get; set; }
    public string DeviceId { get; set; } = "";
    public string CapturedAtUtc { get; set; } = "";
    public string LocalTime { get; set; } = "";
    public string UserSid { get; set; } = "";
    public string UserName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string StatusMessage { get; set; } = "";
    public string ImageDataUrl { get; set; } = "";
}
