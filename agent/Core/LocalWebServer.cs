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
                        var agentSettings = StateStore.LoadAgentSettings();
                        await WriteJsonAsync(stream, 200, new
                        {
                            ok = true,
                            hostname = Environment.MachineName,
                            localTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                            cloudServerUrl = agentSettings.CloudServerUrl,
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

                    if (path == "/api/account-role" && method == "POST")
                    {
                        var body = DeserializeBody<Dictionary<string, string>>(req.Value.Body);
                        if (body is null || !body.TryGetValue("userSid", out var sid) || string.IsNullOrWhiteSpace(sid))
                        {
                            await WriteJsonAsync(stream, 400, new { ok = false, error = "缺少 userSid" });
                            return;
                        }
                        bool makeStd = !body.TryGetValue("makeStandardUser", out var mStr) || !bool.TryParse(mStr, out bool b) || b;
                        var res = WindowsAccountManager.SetAccountStandardOrAdmin(sid, makeStd);
                        await WriteJsonAsync(stream, res.Success ? 200 : 400, new { ok = res.Success, message = res.Message });
                        return;
                    }

                    if (path == "/api/screenshot" && method == "POST")
                    {
                        var settings = StateStore.LoadAgentSettings();
                        var sidMap = WindowsAccountManager.GetInteractiveLocalUsers()
                            .ToDictionary(u => u.Sid, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Name : $"{u.Name} ({u.FullName})", StringComparer.OrdinalIgnoreCase);
                        var shot = ScreenCapturer.CaptureMonitoredSessionSnapshot(settings.DeviceId, StateStore.LoadPolicy(), sidMap);
                        await WriteJsonAsync(stream, 200, shot);
                        return;
                    }

                    if (path == "/api/settings" && method == "POST")
                    {
                        var body = DeserializeBody<Dictionary<string, string>>(req.Value.Body);
                        if (body is null)
                        {
                            await WriteJsonAsync(stream, 400, new { ok = false, error = "无效的参数" });
                            return;
                        }
                        var s = StateStore.LoadAgentSettings();
                        if (body.TryGetValue("cloudServerUrl", out var url) && !string.IsNullOrWhiteSpace(url))
                        {
                            s.CloudServerUrl = url.Trim();
                        }
                        if (body.TryGetValue("cloudApiToken", out var tok) && !string.IsNullOrWhiteSpace(tok))
                        {
                            s.CloudApiToken = tok.Trim();
                        }
                        if (body.TryGetValue("newPin", out var pin) && !string.IsNullOrWhiteSpace(pin))
                        {
                            StateStore.SetPin(s, pin.Trim());
                        }
                        StateStore.SaveAgentSettings(s);
                        await WriteJsonAsync(stream, 200, new { ok = true, message = "本机设置已更新保存" });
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
.wrap{max-width:1020px;margin:24px auto;padding:0 16px}
.card{background:#fff;border-radius:10px;padding:18px;box-shadow:0 1px 3px rgba(0,0,0,.08);margin-bottom:16px}
button{background:#2563eb;color:#fff;border:0;border-radius:6px;padding:7px 13px;cursor:pointer;font-size:13px}
button.sec{background:#eef2ff;color:#1d4ed8}
button.danger{background:#fef2f2;color:#b91c1c}
.acc-row{display:flex;justify-content:space-between;align-items:center;padding:8px 12px;border:1px solid #e5e7eb;border-radius:8px;margin-bottom:6px;background:#f9fafb}
.acc-row.sel{background:#eff6ff;border-color:#bfdbfe}
.badge{display:inline-block;padding:2px 8px;border-radius:99px;font-size:12px;margin-left:8px}
.b-ok{background:#dcfce7;color:#166534}.b-warn{background:#fef3c7;color:#92400e}
input[type=text],input[type=password],input[type=number],select{padding:6px 8px;border:1px solid #d1d5db;border-radius:6px}
table{width:100%;border-collapse:collapse;font-size:13px}
th,td{padding:8px;border-bottom:1px solid #e5e7eb;text-align:left}
</style>
</head>
<body>
<div class="wrap">
  <div id="loginBox" class="card" style="max-width:380px;margin:60px auto">
    <h3>🌱 时光芽 TimeSprout 本机控制台登录</h3>
    <p style="font-size:13px;color:#6b7280">请输入本机管理端设置的网页控制 PIN 码（外出远程控制请使用云端 MSA 域名）：</p>
    <input id="pinInput" type="password" placeholder="输入管理 PIN" style="width:100%;box-sizing:border-box;margin-bottom:12px" onkeydown="if(event.key==='Enter')doLogin()"/>
    <button onclick="doLogin()" style="width:100%">登录控制台</button>
    <p id="loginErr" style="color:#dc2626;font-size:13px"></p>
  </div>
  <div id="appBox" style="display:none">
    <div class="card" style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px">
      <div>
        <h3 style="margin:0">🌱 时光芽 TimeSprout 本机控制台</h3>
        <small id="subInfo" style="color:#6b7280"></small>
      </div>
      <div>
        <label style="margin-right:12px;font-weight:600"><input type="checkbox" id="chkEnabled"/> 启用管控总开关</label>
        <button onclick="savePolicy()">保存并立即生效</button>
      </div>
    </div>
    <div class="card">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px">
        <div>
          <h4 style="margin:0">📸 受监管账号桌面查看</h4>
          <small style="color:#6b7280">仅当受监管账户处于活跃桌面时允许截屏，保护其他家庭成员隐私</small>
        </div>
        <button class="sec" onclick="captureScreen()">📸 立即截屏查看</button>
      </div>
      <div id="shotBox" style="margin-top:10px;display:none">
        <p id="shotMsg" style="font-size:13px;margin:4px 0"></p>
        <img id="shotImg" style="max-width:100%;border-radius:8px;border:1px solid #e5e7eb;display:none"/>
      </div>
    </div>
    <div class="card">
      <h4 id="accTitle" style="margin:0 0 10px 0">1. 勾选需要守护的 Windows 登录账户</h4>
      <div id="accountsList"></div>
    </div>
    <div class="card">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px">
        <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap">
          <h4 style="margin:0">2. 应用可用时段与每日配额</h4>
          <select id="guiFilter" onchange="onFilterModeChange()">
            <option value="gui" selected>🖥️ 仅显示带 GUI 应用 (默认)</option>
            <option value="nogui">⌨️ 仅显示不带 GUI 应用</option>
            <option value="all">全部应用</option>
          </select>
        </div>
        <div>
          <select id="selDiscovered"><option value="">-- 选择本机已安装应用添加 --</option></select>
          <button class="sec" onclick="addSelectedApp()">+ 添加应用</button>
        </div>
      </div>
      <table>
        <thead><tr><th>启用</th><th>应用</th><th>类型</th><th>进程(.exe)</th><th>周一至周五时段</th><th>周六至周日时段</th><th>每日限额(分)</th><th>操作</th></tr></thead>
        <tbody id="rulesBody"></tbody>
      </table>
    </div>
    <div class="card">
      <h4 style="margin:0 0 10px 0">⚙️ 本机 PIN 与云端配对设置</h4>
      <div style="display:flex;gap:10px;flex-wrap:wrap;align-items:center">
        <input id="setUrl" type="text" placeholder="云端地址 (如 https://sprout.ciyuanllm.net)" style="width:270px"/>
        <input id="setToken" type="password" placeholder="新设备同步 Token (留空不改)" style="width:200px"/>
        <input id="setPin" type="password" placeholder="修改本机 PIN (留空不改)" style="width:170px"/>
        <button class="sec" onclick="saveSettings()">更新本机设置</button>
      </div>
    </div>
  </div>
</div>
<script>
let state=null;
function esc(s){return String(s||'').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');}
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

  const savedTargets=state.policy.targetUsers||[];
  const tSet=new Set(savedTargets.map(x=>x.toLowerCase()));
  document.getElementById('accountsList').innerHTML=(state.accounts||[]).map((a,idx)=>{
    const checked = savedTargets.length>0 ? tSet.has(a.sid.toLowerCase()) : (!a.isAdmin);
    return `<div class="acc-row ${checked?'sel':''}" id="accRow_${idx}">
      <label style="cursor:pointer;font-weight:${checked?'600':'400'}">
        <input type="checkbox" class="accChk" value="${esc(a.sid)}" data-label="${esc(a.name)}" ${checked?'checked':''} onchange="onAccToggle(${idx},this.checked)"/>
        ${esc(a.name)} ${a.fullName?'('+esc(a.fullName)+')':''}
        <span class="badge ${a.isAdmin?'b-warn':'b-ok'}">${a.isAdmin?'管理员 (建议设为标准用户)':'标准用户 (防绕过已生效)'}</span>
      </label>
      <button class="sec" onclick="toggleRole('${esc(a.sid)}',${a.isAdmin})">${a.isAdmin?'设为标准用户':'设为管理员'}</button>
    </div>`;
  }).join('') || '<p style="color:#dc2626">未检测到本地用户</p>';
  updateAccHeader();

  document.getElementById('setUrl').value=state.cloudServerUrl||'';
  populateDiscoveredDropdown();
  renderRules();
}
function isRuleGui(r){
  if(typeof r.isGui==='boolean'){
    const found=(state.discoveredApps||[]).find(a=>a.exe.toLowerCase()===(r.processName||'').toLowerCase());
    return found ? (found.isGui!==false) : r.isGui;
  }
  return true;
}
function populateDiscoveredDropdown(){
  const mode=document.getElementById('guiFilter').value;
  const sel=document.getElementById('selDiscovered');
  const items=(state.discoveredApps||[]).map((a,i)=>({a,i})).filter(({a})=>mode==='all' || (mode==='gui' ? a.isGui!==false : a.isGui===false));
  sel.innerHTML=`<option value="">-- 选择已安装应用 (${items.length} 款) --</option>`+items.map(({a,i})=>`<option value="${i}">${a.isGui!==false?'🖥️':'⌨️'} ${esc(a.name)} (${esc(a.exe)})</option>`).join('');
}
function onFilterModeChange(){
  populateDiscoveredDropdown();
  renderRules();
}
function onAccToggle(idx,checked){
  const row=document.getElementById('accRow_'+idx);
  if(row) row.className='acc-row'+(checked?' sel':'');
  updateAccHeader();
}
function updateAccHeader(){
  const names=[...document.querySelectorAll('.accChk:checked')].map(x=>x.getAttribute('data-label'));
  document.getElementById('accTitle').textContent=names.length?`1. 勾选需要守护的 Windows 登录账户（已选 ${names.length} 个：${names.join('、')}）`:'1. 勾选需要守护的 Windows 登录账户（当前未勾选）';
}
async function toggleRole(sid,currentlyAdmin){
  const r=await fetch('/api/account-role',{method:'POST',body:JSON.stringify({userSid:sid,makeStandardUser:String(currentlyAdmin)})});
  const j=await r.json();
  alert(j.message||j.error);
  if(j.ok)loadState();
}
function addSelectedApp(){
  const idx=document.getElementById('selDiscovered').value;
  if(idx==='')return;
  const app=state.discoveredApps[parseInt(idx)];
  if(!state.policy.rules.find(r=>r.processName.toLowerCase()===app.exe.toLowerCase())){
    state.policy.rules.unshift({appName:app.name,processName:app.exe,isGui:app.isGui!==false,enabled:true,weekdaySchedule:'18:00-20:30',weekendSchedule:'09:30-11:30, 15:00-20:30',dailyLimitMinutes:0});
    renderRules();
  }
}
function renderRules(){
  const mode=document.getElementById('guiFilter').value;
  const tb=document.getElementById('rulesBody');
  tb.innerHTML=(state.policy.rules||[]).map((r,i)=>({r,i})).filter(({r})=>{
    const g=isRuleGui(r);
    return mode==='all' || (mode==='gui' ? g : !g);
  }).map(({r,i})=>{
    const g=isRuleGui(r);
    return `<tr>
    <td><input type="checkbox" ${r.enabled?'checked':''} onchange="state.policy.rules[${i}].enabled=this.checked"/></td>
    <td><input type="text" value="${esc(r.appName)}" onchange="state.policy.rules[${i}].appName=this.value" style="width:110px"/></td>
    <td><span class="badge ${g?'b-ok':'b-warn'}" style="margin:0">${g?'GUI':'无GUI'}</span></td>
    <td><input type="text" value="${esc(r.processName)}" onchange="state.policy.rules[${i}].processName=this.value" style="width:120px"/></td>
    <td><input type="text" value="${esc(r.weekdaySchedule)}" onchange="state.policy.rules[${i}].weekdaySchedule=this.value" style="width:130px"/></td>
    <td><input type="text" value="${esc(r.weekendSchedule)}" onchange="state.policy.rules[${i}].weekendSchedule=this.value" style="width:150px"/></td>
    <td><input type="number" value="${r.dailyLimitMinutes||0}" onchange="state.policy.rules[${i}].dailyLimitMinutes=parseInt(this.value||'0')" style="width:65px"/></td>
    <td><button class="sec" onclick="grantBonus('${esc(r.processName)}')">+15分</button> <button class="danger" onclick="state.policy.rules.splice(${i},1);renderRules()">删</button></td>
  </tr>`;
  }).join('');
}
async function savePolicy(){
  state.policy.enabled=document.getElementById('chkEnabled').checked;
  state.policy.targetUsers=[...document.querySelectorAll('.accChk:checked')].map(x=>x.value);
  if(state.policy.enabled && state.policy.targetUsers.length===0 && !confirm('当前未勾选任何受控账户，确定保存吗？')) return;
  const r=await fetch('/api/policy',{method:'POST',body:JSON.stringify(state.policy)});
  const j=await r.json();
  alert(j.ok?`已保存并立即生效！（受控账户：${state.policy.targetUsers.length} 个）`:('保存失败：'+j.error));
  if(j.ok)loadState();
}
async function grantBonus(proc){
  await fetch('/api/bonus',{method:'POST',body:JSON.stringify({processName:proc,minutes:'15'})});
  alert('已临时放行 15 分钟！');
  loadState();
}
async function captureScreen(){
  const box=document.getElementById('shotBox'),msg=document.getElementById('shotMsg'),img=document.getElementById('shotImg');
  box.style.display='block'; msg.textContent='正在获取受监管桌面画面...'; img.style.display='none';
  const r=await fetch('/api/screenshot',{method:'POST'});
  const j=await r.json();
  msg.textContent=`[${j.localTime||''}] ${j.statusMessage||''}`;
  if(j.ok && j.imageDataUrl){img.src=j.imageDataUrl;img.style.display='block';}
}
async function saveSettings(){
  const r=await fetch('/api/settings',{method:'POST',body:JSON.stringify({
    cloudServerUrl:document.getElementById('setUrl').value,
    cloudApiToken:document.getElementById('setToken').value,
    newPin:document.getElementById('setPin').value
  })});
  const j=await r.json();
  alert(j.message||j.error);
  document.getElementById('setToken').value='';
  document.getElementById('setPin').value='';
}
loadState();
</script>
</body>
</html>
""";
}
