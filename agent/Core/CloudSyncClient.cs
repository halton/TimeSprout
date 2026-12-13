using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TimeSprout.Models;

namespace TimeSprout.Core;

public sealed class CloudSyncClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly List<string> _pendingAckCommandIds = new();
    private List<DiscoveredAppInfo> _cachedDiscoveredApps = new();
    private DateTime _lastAppScanUtc = DateTime.MinValue;
    private bool _sentInitialSeed;

    public string LastSyncStatus { get; private set; } = "未配置云端地址";

    public CloudSyncClient()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
    }

    public async Task SyncOnceAsync(
        AgentSettings settings,
        EnforcerEngine enforcer,
        List<RunningAppInfo> currentRunningApps,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(settings.CloudServerUrl) || string.IsNullOrWhiteSpace(settings.CloudApiToken))
        {
            LastSyncStatus = "仅本地模式（未配置云端地址或密钥）";
            return;
        }

        try
        {
            if (_cachedDiscoveredApps.Count == 0 || (DateTime.UtcNow - _lastAppScanUtc).TotalMinutes >= 10)
            {
                _cachedDiscoveredApps = AppDiscovery.ScanInstalledApps();
                _lastAppScanUtc = DateTime.UtcNow;
            }

            var localPolicy = StateStore.LoadPolicy();
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            var usage = StateStore.LoadUsage(today);
            var accounts = WindowsAccountManager.GetInteractiveLocalUsers();

            var reqBody = new AgentSyncRequest
            {
                DeviceId = string.IsNullOrWhiteSpace(settings.DeviceId) ? Environment.MachineName.ToLowerInvariant() : settings.DeviceId,
                Hostname = Environment.MachineName,
                AgentVersion = typeof(CloudSyncClient).Assembly.GetName().Version?.ToString() ?? "1.0.0",
                LocalTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                LocalDate = today,
                KnownPolicyVersion = _sentInitialSeed ? localPolicy.Version : 0,
                AckedCommandIds = _pendingAckCommandIds.ToList(),
                InitialPolicy = _sentInitialSeed ? null : localPolicy,
                Accounts = accounts,
                DiscoveredApps = _cachedDiscoveredApps,
                RunningApps = currentRunningApps,
                UsageTodaySeconds = usage.Users,
                RecentLogs = StateStore.ReadRecentLogs(50)
            };

            string endpoint = settings.CloudServerUrl.TrimEnd('/') + "/api/agent/sync";
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.CloudApiToken.Trim());
            req.Content = new StringContent(JsonSerializer.Serialize(reqBody, StateStore.JsonOptions), Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                LastSyncStatus = $"云端同步返回 HTTP {(int)resp.StatusCode}";
                return;
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            var syncResp = JsonSerializer.Deserialize<AgentSyncResponse>(json, StateStore.JsonOptions);
            if (syncResp is null || !syncResp.Ok)
            {
                LastSyncStatus = "云端返回无效响应";
                return;
            }

            _sentInitialSeed = true;
            _pendingAckCommandIds.Clear();

            if (syncResp.PolicyUpdated && syncResp.Policy is not null)
            {
                StateStore.SavePolicy(syncResp.Policy);
                StateStore.AppendLog($"已从云端同步最新管控策略 (v{syncResp.Policy.Version})");
            }

            if (syncResp.Commands is { Count: > 0 })
            {
                var sidToName = accounts.ToDictionary(
                    u => u.Sid,
                    u => string.IsNullOrWhiteSpace(u.FullName) ? u.Name : $"{u.Name} ({u.FullName})",
                    StringComparer.OrdinalIgnoreCase);

                var otherCommands = new List<RemoteCommand>();
                foreach (var cmd in syncResp.Commands)
                {
                    if (string.Equals(cmd.Type, "capture_screenshot", StringComparison.OrdinalIgnoreCase))
                    {
                        var shot = ScreenCapturer.CaptureMonitoredSessionSnapshot(
                            reqBody.DeviceId,
                            StateStore.LoadPolicy(),
                            sidToName);
                        await UploadScreenshotAsync(settings, shot, ct);
                        if (!string.IsNullOrWhiteSpace(cmd.Id))
                        {
                            _pendingAckCommandIds.Add(cmd.Id);
                        }
                    }
                    else
                    {
                        otherCommands.Add(cmd);
                    }
                }

                if (otherCommands.Count > 0)
                {
                    enforcer.ExecuteRemoteCommands(otherCommands, _pendingAckCommandIds);
                }
            }

            LastSyncStatus = $"已同步 ({DateTime.Now:HH:mm:ss})";
        }
        catch (Exception ex)
        {
            LastSyncStatus = $"云端离线，使用本地缓存规则 ({ex.GetType().Name})";
        }
    }

    private async Task UploadScreenshotAsync(AgentSettings settings, ScreenshotPayload shot, CancellationToken ct)
    {
        try
        {
            string shotEndpoint = settings.CloudServerUrl.TrimEnd('/') + "/api/agent/screenshot";
            using var req = new HttpRequestMessage(HttpMethod.Post, shotEndpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.CloudApiToken.Trim());
            req.Content = new StringContent(JsonSerializer.Serialize(shot, StateStore.JsonOptions), Encoding.UTF8, "application/json");
            using var _ = await _http.SendAsync(req, ct);
        }
        catch (Exception ex)
        {
            StateStore.AppendLog($"上传远程截屏失败: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
