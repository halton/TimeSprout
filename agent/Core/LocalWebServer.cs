using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TimeSprout.Models;

namespace TimeSprout.Core;

public sealed class LocalWebServer : IDisposable
{
    private TcpListener? _listener;
    private readonly EnforcerEngine _enforcer;
    private readonly Func<List<RunningAppInfo>> _getRunningApps;
    private readonly Dictionary<string, DateTimeOffset> _sessions = new();
    private CancellationTokenSource? _cts;

    public int BoundPort { get; private set; }

    public LocalWebServer(EnforcerEngine enforcer, Func<List<RunningAppInfo>> getRunningApps)
    {
        _enforcer = enforcer;
        _getRunningApps = getRunningApps;
    }

    public void Start(AgentSettings settings)
    {
        if (!settings.LocalWebEnabled) return;
        int port = settings.LocalWebPort is >= 0 and < 65536 ? settings.LocalWebPort : 8765;

        try
        {
            var bindIp = settings.LocalWebAllowLan ? IPAddress.Any : IPAddress.Loopback;
            _listener = new TcpListener(bindIp, port);
            _listener.Start();
            BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        catch (Exception ex)
        {
            StateStore.AppendLog($"本地网页服务启动失败 (端口 {port}): {ex.Message}");
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client), ct);
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                using var stream = client.GetStream();
                var req = await ReadHttpRequestAsync(stream);
                if (req is null) return;

                string path = req.Value.Path;
                string method = req.Value.Method;

                if (path == "/api/login" && method == "POST")
                {
                    var body = DeserializeBody<Dictionary<string, string>>(req.Value.Body);
                    string pin = body is not null && body.TryGetValue("pin", out var p) ? p : "";
                    var settings = StateStore.LoadAgentSettings();
                    if (string.IsNullOrEmpty(settings.LocalWebPinHash))
                    {
                        await WriteJsonAsync(stream, 403, new { ok = false, error = "尚未设置本机网页控制 PIN 码，请先在本机桌面管理端设置 PIN。" });
                        return;
                    }
                    if (!StateStore.VerifyPin(settings, pin))
                    {
                        await Task.Delay(400);
                        await WriteJsonAsync(stream, 401, new { ok = false, error = "PIN 码不正确" });
                        return;
                    }

                    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                    lock (_sessions)
                    {
                        _sessions[token] = DateTimeOffset.UtcNow.AddHours(12);
                    }
                    await WriteJsonAsync(stream, 200, new { ok = true }, $"Set-Cookie: ts_local_sess={token}; Path=/; HttpOnly; SameSite=Strict\r\n");
                    return;
                }

                if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsAuthenticated(req.Value.CookieHeader))
                    {
                        await WriteJsonAsync(stream, 401, new { ok = false, error = "请先输入管理 PIN 登录" });
                        return;
                    }

                    if (path == "/api/state" && method == "GET")
                    {
                        string today = DateTime.Now.ToString("yyyy-MM-dd");
                        await WriteJsonAsync(stream, 200, new
                        {
                            ok = true,
                            hostname = Environment.MachineName,
                            localTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                            policy = StateStore.LoadPolicy(),
                            accounts = WindowsAccountManager.GetInteractiveLocalUsers(),
                            discoveredApps = AppDiscovery.ScanInstalledApps(),
                            runningApps = _getRunningApps(),
                            usage = StateStore.LoadUsage(today).Users,
                            logs = StateStore.ReadRecentLogs(50)
                        });
                        return;
                    }

                    if (path == "/api/policy" && method == "POST")
                    {
                        var updated = DeserializeBody<PolicyConfig>(req.Value.Body);
                        if (updated is null)
                        {
                            await WriteJsonAsync(stream, 400, new { ok = false, error = "无效的策略 JSON" });
                            return;
                        }
                        foreach (var r in updated.Rules)
                        {
                            if (!ScheduleEvaluator.IsValidScheduleFormat(r.WeekdaySchedule) ||
                                !ScheduleEvaluator.IsValidScheduleFormat(r.WeekendSchedule))
                            {
                                await WriteJsonAsync(stream, 400, new { ok = false, error = $"应用「{r.AppName}」的时段格式无效" });
                                return;
                            }
                        }
                        var current = StateStore.LoadPolicy();
                        updated.Version = Math.Max(current.Version, updated.Version) + 1;
                        updated.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
                        StateStore.SavePolicy(updated);
                        _enforcer.RunEnforcementTick(updated);
                        await WriteJsonAsync(stream, 200, new { ok = true, policy = updated });
                        return;
                    }

                    if (path == "/api/bonus" && method == "POST")
                    {
                        var body = DeserializeBody<Dictionary<string, string>>(req.Value.Body);
                        if (body is null || !body.TryGetValue("processName", out var procName))
                        {
                            await WriteJsonAsync(stream, 400, new { ok = false, error = "缺少 processName" });
                            return;
                        }
                        int mins = body.TryGetValue("minutes", out var mStr) && int.TryParse(mStr, out int m) ? m : 15;
                        var policy = StateStore.LoadPolicy();
                        var rule = policy.Rules.FirstOrDefault(x => string.Equals(x.ProcessName, procName, StringComparison.OrdinalIgnoreCase));
                        if (rule is not null)
                        {
                            string today = DateTime.Now.ToString("yyyy-MM-dd");
                            if (rule.BonusDate != today) { rule.BonusDate = today; rule.BonusMinutesToday = 0; }
                            rule.BonusMinutesToday += mins;
                            rule.AllowUntilUtc = DateTimeOffset.UtcNow.AddMinutes(mins).ToString("O");
                            policy.Version++;
                            policy.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
                            StateStore.SavePolicy(policy);
                            StateStore.AppendLog($"本地网页临时放行: 「{rule.AppName}」+{mins} 分钟");
                        }
                        await WriteJsonAsync(stream, 200, new { ok = true, policy });
                        return;
                    }
                }

                byte[] html = Encoding.UTF8.GetBytes(LocalConsoleHtml);
                await WriteHttpResponseAsync(stream, 200, "text/html; charset=utf-8", html);
            }
            catch
            {
            }
        }
    }

    private static async Task<(string Method, string Path, string CookieHeader, string Body)?> ReadHttpRequestAsync(NetworkStream stream)
    {
        using var ms = new MemoryStream();
        byte[] buf = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0 && ms.Length < 65536)
        {
            int n = await stream.ReadAsync(buf);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }
        if (headerEnd < 0) return null;

        byte[] raw = ms.GetBuffer();
        int totalRead = (int)ms.Length;
        string headerText = Encoding.UTF8.GetString(raw, 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        string[] reqLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (reqLine.Length < 2) return null;
        string method = reqLine[0].ToUpperInvariant();
        string fullTarget = reqLine[1];
        int qIdx = fullTarget.IndexOf('?');
        string path = qIdx >= 0 ? fullTarget[..qIdx] : fullTarget;

        int contentLen = 0;
        string cookieHeader = "";
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            string name = lines[i][..colon].Trim();
            string val = lines[i][(colon + 1)..].Trim();
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(val, out contentLen);
            }
            else if (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
            {
                cookieHeader = val;
            }
        }

        int bodyStart = headerEnd + 4;
        int alreadyBody = totalRead - bodyStart;
        using var bodyStream = new MemoryStream();
        if (alreadyBody > 0)
        {
            bodyStream.Write(raw, bodyStart, Math.Min(alreadyBody, Math.Max(contentLen, alreadyBody)));
        }
        while (bodyStream.Length < contentLen && bodyStream.Length < 1_048_576)
        {
            int n = await stream.ReadAsync(buf, 0, Math.Min(buf.Length, contentLen - (int)bodyStream.Length));
            if (n <= 0) break;
            bodyStream.Write(buf, 0, n);
        }

        string body = Encoding.UTF8.GetString(bodyStream.ToArray());
        return (method, path, cookieHeader, body);
    }

    private static int FindHeaderEnd(byte[] data, int len)
    {
        for (int i = 0; i <= len - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    private bool IsAuthenticated(string cookieHeader)
    {
        if (string.IsNullOrEmpty(cookieHeader)) return false;
        string? token = null;
        foreach (var part in cookieHeader.Split(';'))
        {
            var kv = part.Trim().Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim() == "ts_local_sess")
            {
                token = kv[1].Trim();
                break;
            }
        }
        if (string.IsNullOrEmpty(token)) return false;
        lock (_sessions)
        {
            if (_sessions.TryGetValue(token, out var exp) && exp > DateTimeOffset.UtcNow)
            {
                return true;
            }
            _sessions.Remove(token);
            return false;
        }
    }

    private static T? DeserializeBody<T>(string raw) where T : class
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<T>(raw, StateStore.JsonOptions); }
        catch { return null; }
    }

    private static Task WriteJsonAsync(NetworkStream stream, int status, object obj, string extraHeaders = "")
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj, StateStore.JsonOptions));
        return WriteHttpResponseAsync(stream, status, "application/json; charset=utf-8", bytes, extraHeaders);
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int status, string contentType, byte[] body, string extraHeaders = "")
    {
        string statusText = status switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            _ => "Error"
        };
        string header = $"HTTP/1.1 {status} {statusText}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n{extraHeaders}\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes);
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
    }

    private const string LocalConsoleHtml = """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1"/>
<title>TimeSprout 本机网页控制台</title>
<style>
body{font-family:"Microsoft YaHei UI",system-ui,sans-serif;background:#f3f6fa;margin:0;color:#1f2937}
.wrap{max-width:980px;margin:24px auto;padding:0 16px}
.card{background:#fff;border-radius:10px;padding:18px;box-shadow:0 1px 3px rgba(0,0,0,.08);margin-bottom:16px}
button{background:#2563eb;color:#fff;border:0;border-radius:6px;padding:8px 14px;cursor:pointer;font-size:13px}
button.sec{background:#eef2ff;color:#1d4ed8}
input[type=text],input[type=password],input[type=number]{padding:6px 8px;border:1px solid #d1d5db;border-radius:6px}
table{width:100%;border-collapse:collapse;font-size:13px}
th,td{padding:8px;border-bottom:1px solid #e5e7eb;text-align:left}
</style>
</head>
<body>
<div class="wrap">
  <div id="loginBox" class="card" style="max-width:380px;margin:60px auto">
    <h3>🌱 时光芽 TimeSprout 本机控制台登录</h3>
    <p style="font-size:13px;color:#6b7280">请输入本机管理端设置的网页控制 PIN 码（外出远程控制请使用云端 MSA 域名）：</p>
    <input id="pinInput" type="password" placeholder="输入管理 PIN" style="width:100%;box-sizing:border-box;margin-bottom:12px"/>
    <button onclick="doLogin()" style="width:100%">登录控制台</button>
    <p id="loginErr" style="color:#dc2626;font-size:13px"></p>
  </div>
  <div id="appBox" style="display:none">
    <div class="card" style="display:flex;justify-content:space-between;align-items:center">
      <div>
        <h3 style="margin:0">🌱 时光芽 TimeSprout 本机控制台</h3>
        <small id="subInfo" style="color:#6b7280"></small>
      </div>
      <div>
        <label style="margin-right:12px"><input type="checkbox" id="chkEnabled"/> 启用管控总开关</label>
        <button onclick="savePolicy()">保存并立即生效</button>
      </div>
    </div>
    <div class="card">
      <h4 style="margin-top:0">受控 Windows 登录账户</h4>
      <div id="accountsList"></div>
    </div>
    <div class="card">
      <h4 style="margin-top:0">应用可用时段与每日配额</h4>
      <table>
        <thead><tr><th>启用</th><th>应用</th><th>进程(.exe)</th><th>平日时段</th><th>周末时段</th><th>每日限额(分)</th><th>临时放行</th></tr></thead>
        <tbody id="rulesBody"></tbody>
      </table>
    </div>
  </div>
</div>
<script>
let state=null;
async function doLogin(){
  const r=await fetch('/api/login',{method:'POST',body:JSON.stringify({pin:document.getElementById('pinInput').value})});
  const j=await r.json();
  if(!j.ok){document.getElementById('loginErr').textContent=j.error;return;}
  loadState();
}
async function loadState(){
  const r=await fetch('/api/state');
  if(r.status===401){document.getElementById('loginBox').style.display='block';document.getElementById('appBox').style.display='none';return;}
  state=await r.json();
  document.getElementById('loginBox').style.display='none';
  document.getElementById('appBox').style.display='block';
  document.getElementById('subInfo').textContent=`主机: ${state.hostname} | 时间: ${state.localTime}`;
  document.getElementById('chkEnabled').checked=state.policy.enabled;
  const tSet=new Set((state.policy.targetUsers||[]).map(x=>x.toLowerCase()));
  document.getElementById('accountsList').innerHTML=state.accounts.map(a=>
    `<label style="margin-right:16px"><input type="checkbox" class="accChk" value="${a.sid}" ${tSet.has(a.sid.toLowerCase())?'checked':''}/> ${a.name} ${a.fullName?'('+a.fullName+')':''} [${a.isAdmin?'管理员':'标准用户'}]</label>`
  ).join('');
  renderRules();
}
function renderRules(){
  const tb=document.getElementById('rulesBody');
  tb.innerHTML=(state.policy.rules||[]).map((r,i)=>`<tr>
    <td><input type="checkbox" ${r.enabled?'checked':''} onchange="state.policy.rules[${i}].enabled=this.checked"/></td>
    <td><input type="text" value="${r.appName||''}" onchange="state.policy.rules[${i}].appName=this.value" style="width:110px"/></td>
    <td><input type="text" value="${r.processName||''}" onchange="state.policy.rules[${i}].processName=this.value" style="width:120px"/></td>
    <td><input type="text" value="${r.weekdaySchedule||''}" onchange="state.policy.rules[${i}].weekdaySchedule=this.value" style="width:135px"/></td>
    <td><input type="text" value="${r.weekendSchedule||''}" onchange="state.policy.rules[${i}].weekendSchedule=this.value" style="width:155px"/></td>
    <td><input type="number" value="${r.dailyLimitMinutes||0}" onchange="state.policy.rules[${i}].dailyLimitMinutes=parseInt(this.value||'0')" style="width:70px"/></td>
    <td><button class="sec" onclick="grantBonus('${r.processName}')">+15分钟</button></td>
  </tr>`).join('');
}
async function savePolicy(){
  state.policy.enabled=document.getElementById('chkEnabled').checked;
  state.policy.targetUsers=[...document.querySelectorAll('.accChk:checked')].map(x=>x.value);
  const r=await fetch('/api/policy',{method:'POST',body:JSON.stringify(state.policy)});
  const j=await r.json();
  alert(j.ok?'已保存并立即生效！':('保存失败：'+j.error));
  if(j.ok)loadState();
}
async function grantBonus(proc){
  await fetch('/api/bonus',{method:'POST',body:JSON.stringify({processName:proc,minutes:'15'})});
  alert('已临时放行 15 分钟！');
  loadState();
}
loadState();
</script>
</body>
</html>
""";
}
