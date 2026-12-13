export function renderWebConsoleHtml(msaClientId: string, msaTenant: string): string {
  const safeClientId = JSON.stringify(msaClientId || "");
  const safeTenant = JSON.stringify(msaTenant || "common");

  return `<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1" />
  <title>时光芽 TimeSprout · 儿童健康用网守护中心</title>
  <style>
    :root {
      --bg: #f1f5f9;
      --card: #ffffff;
      --primary: #2563eb;
      --primary-hover: #1d4ed8;
      --danger: #dc2626;
      --success: #059669;
      --text: #0f172a;
      --muted: #64748b;
      --border: #e2e8f0;
    }
    * { box-sizing: border-box; }
    body {
      margin: 0;
      font-family: -apple-system, BlinkMacSystemFont, "Microsoft YaHei UI", "Segoe UI", sans-serif;
      background: var(--bg);
      color: var(--text);
      font-size: 14px;
    }
    .nav {
      background: #0f172a;
      color: #fff;
      padding: 12px 20px;
      display: flex;
      justify-content: space-between;
      align-items: center;
      flex-wrap: wrap;
      gap: 10px;
    }
    .nav-brand { font-size: 16px; font-weight: 700; display: flex; align-items: center; gap: 10px; }
    .badge {
      display: inline-block;
      padding: 2px 8px;
      border-radius: 999px;
      font-size: 12px;
      font-weight: 600;
    }
    .badge-ok { background: #dcfce7; color: #166534; }
    .badge-warn { background: #fef3c7; color: #92400e; }
    .container { max-width: 1120px; margin: 20px auto; padding: 0 14px; }
    .card {
      background: var(--card);
      border: 1px solid var(--border);
      border-radius: 12px;
      padding: 16px 18px;
      margin-bottom: 16px;
      box-shadow: 0 1px 2px rgba(15, 23, 42, 0.04);
    }
    .btn {
      border: 1px solid transparent;
      border-radius: 8px;
      padding: 8px 14px;
      font-size: 13px;
      font-weight: 600;
      cursor: pointer;
      transition: all .15s;
    }
    .btn-primary { background: var(--primary); color: #fff; }
    .btn-primary:hover { background: var(--primary-hover); }
    .btn-outline { background: #fff; border-color: var(--border); color: var(--text); }
    .btn-outline:hover { background: #f8fafc; }
    .btn-soft { background: #eff6ff; color: var(--primary); }
    .btn-danger { background: #fef2f2; color: var(--danger); border-color: #fecaca; }
    .msa-btn {
      display: flex;
      align-items: center;
      justify-content: center;
      gap: 10px;
      width: 100%;
      padding: 12px 18px;
      font-size: 15px;
      background: #2f2f2f;
      color: #fff;
      border: none;
      border-radius: 8px;
      cursor: pointer;
      font-weight: 600;
    }
    .msa-btn:hover { background: #1a1a1a; }
    .tabs { display: flex; gap: 8px; margin-bottom: 14px; overflow-x: auto; padding-bottom: 4px; }
    .tab {
      padding: 8px 16px;
      border-radius: 8px;
      background: #e2e8f0;
      color: #334155;
      font-weight: 600;
      cursor: pointer;
      white-space: nowrap;
      border: none;
    }
    .tab.active { background: var(--primary); color: #fff; }
    input[type="text"], input[type="number"], select {
      padding: 7px 10px;
      border: 1px solid var(--border);
      border-radius: 7px;
      font-size: 13px;
    }
    .rule-grid { display: grid; gap: 10px; }
    .rule-row {
      display: grid;
      grid-template-columns: 54px 1.2fr 1.3fr 1.3fr 95px 110px auto;
      gap: 10px;
      align-items: center;
      padding: 10px 12px;
      border: 1px solid var(--border);
      border-radius: 10px;
      background: #fafcff;
    }
    @media (max-width: 860px) {
      .rule-row {
        grid-template-columns: 1fr 1fr;
      }
    }
    .modal-mask {
      position: fixed; inset: 0; background: rgba(15,23,42,.5);
      display: none; align-items: center; justify-content: center; padding: 16px; z-index: 50;
    }
    .modal {
      background: #fff; border-radius: 12px; max-width: 620px; width: 100%;
      max-height: 85vh; display: flex; flex-direction: column; padding: 18px;
    }
    pre {
      background: #0f172a; color: #e2e8f0; padding: 12px; border-radius: 8px;
      overflow-x: auto; font-size: 12px; line-height: 1.5;
    }
  </style>
</head>
<body>
  <div class="nav">
    <div class="nav-brand">
      <span>🌱 时光芽 TimeSprout · 健康用网守护</span>
      <span id="onlineBadge" class="badge badge-warn" style="display:none">检测中</span>
    </div>
    <div id="navRight" style="display:none; align-items:center; gap:10px; flex-wrap:wrap;">
      <select id="deviceSelect" onchange="switchDevice(this.value)"></select>
      <button class="btn btn-outline" style="padding:5px 10px;font-size:12px" onclick="showPairModal()">+ 配对电脑命令</button>
      <span id="adminEmail" style="font-size:12px;color:#cbd5e1"></span>
      <button class="btn btn-outline" style="padding:5px 10px;font-size:12px" onclick="logout()">退出</button>
    </div>
  </div>

  <!-- Login View -->
  <div id="loginView" class="container" style="max-width:460px;margin-top:64px;display:none;">
    <div class="card" style="padding:28px 24px;text-align:center;">
      <h2 style="margin:0 0 8px 0;">登录应用可用时段管控中心</h2>
      <p style="color:var(--muted);margin:0 0 22px 0;">仅限授权家长的 Microsoft 账户（MSA）登录后控制受管电脑</p>
      <button class="msa-btn" onclick="startMsaLogin()">
        <svg width="18" height="18" viewBox="0 0 21 21"><rect x="1" y="1" width="9" height="9" fill="#f25022"/><rect x="11" y="1" width="9" height="9" fill="#7fba00"/><rect x="1" y="11" width="9" height="9" fill="#00a4ef"/><rect x="11" y="11" width="9" height="9" fill="#ffb900"/></svg>
        <span>使用 Microsoft 账户 (MSA) 登录</span>
      </button>
      <p id="loginError" style="color:var(--danger);margin-top:14px;font-size:13px;"></p>
      <div id="setupGuide" style="display:none;text-align:left;margin-top:18px;padding-top:14px;border-top:1px solid var(--border);font-size:12.5px;color:#334155;">
        <strong>首次启用 MSA 登录配置提示：</strong>
        <ol style="padding-left:18px;line-height:1.6;">
          <li>打开 <a href="https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade" target="_blank">Azure 应用注册</a> → 新注册。</li>
          <li>受支持的账户类型选 <b>个人 Microsoft 账户（或任何组织目录+个人账户）</b>。</li>
          <li>重定向 URI 平台选 <b>单页应用程序 (SPA)</b>，填写：<code id="originUrl"></code></li>
          <li>将该应用的 <code>应用程序(客户端) ID</code> 填入 Worker 环境变量 <code>MSA_CLIENT_ID</code>。</li>
        </ol>
      </div>
    </div>
  </div>

  <!-- Main Console View -->
  <div id="consoleView" class="container" style="display:none;">
    <div class="card" style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:12px;">
      <div>
        <label style="font-size:15px;font-weight:700;cursor:pointer;display:flex;align-items:center;gap:8px;">
          <input type="checkbox" id="chkMaster" style="width:18px;height:18px" onchange="markDirty()" />
          <span>启用应用可用时段管控总开关</span>
        </label>
        <div id="deviceMeta" style="color:var(--muted);font-size:12px;margin-top:4px;"></div>
      </div>
      <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;">
        <button class="btn btn-soft" onclick="jumpAndCaptureScreenshot()">📸 截屏看受监管桌面</button>
        <button class="btn btn-outline" onclick="refreshDevice()">刷新状态</button>
        <button id="btnSave" class="btn btn-primary" onclick="savePolicy()">保存设置并同步到电脑</button>
      </div>
    </div>

    <div class="tabs">
      <button class="tab active" id="tabBtnRules" onclick="switchTab('rules', this)">⏰ 应用允许时段与限额</button>
      <button class="tab" id="tabBtnAccounts" onclick="switchTab('accounts', this)">👤 受控 Windows 登录账户</button>
      <button class="tab" id="tabBtnScreen" onclick="switchTab('screen', this)">📸 实时画面查看</button>
      <button class="tab" id="tabBtnLive" onclick="switchTab('live', this)">⚡ 实时运行与远程关闭</button>
      <button class="tab" onclick="switchTab('logs', this)">📋 拦截日志</button>
    </div>

    <!-- Tab: Rules -->
    <div id="tab-rules" class="card">
      <div style="display:flex;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:12px;">
        <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
          <select id="ruleGuiFilter" onchange="renderAll()" style="font-weight:600;border-color:#93c5fd;background:#eff6ff;color:#1d4ed8;">
            <option value="gui" selected>🖥️ 带 GUI 应用 (默认)</option>
            <option value="nogui">⌨️ 不带 GUI 应用</option>
            <option value="all">全部应用</option>
          </select>
          <button class="btn btn-soft" onclick="openAppPicker()">+ 从电脑已安装应用添加</button>
          <button class="btn btn-outline" onclick="addBlankRule()">+ 手动输入 .exe</button>
          <button class="btn btn-outline" onclick="applyPreset('18:00-20:30','09:30-11:30, 15:00-20:30')">全部设为：平日晚间+周末</button>
          <button class="btn btn-outline" onclick="applyPreset('禁止','09:30-11:30, 15:00-20:30')">全部设为：仅周末</button>
        </div>
        <div style="font-size:12px;color:var(--muted);align-self:center;">
          时段填 <code>18:00-20:30</code> 或多段逗号分隔；填 <code>禁止</code>=全天禁用；填 <code>全天</code>=不限时
        </div>
      </div>
      <div id="rulesContainer" class="rule-grid"></div>
    </div>

    <!-- Tab: Accounts -->
    <div id="tab-accounts" class="card" style="display:none;">
      <h4 style="margin:0 0 10px 0;">勾选需要守护的 Windows 登录账户（如儿童专属账户）：</h4>
      <p style="color:var(--muted);font-size:12.5px;margin-top:0;">建议受控账户保持为「标准用户」，防止在本机绕过管控或关闭微软家庭安全。</p>
      <div id="accountsContainer" style="display:grid;gap:10px;"></div>
    </div>

    <!-- Tab: Screen Capture -->
    <div id="tab-screen" class="card" style="display:none;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;margin-bottom:12px;">
        <div>
          <h4 style="margin:0 0 4px 0;">📸 受监管账号实时桌面截屏</h4>
          <small style="color:var(--muted);">隐私保护：仅当已勾选的受监管账号正在活跃使用桌面时允许截屏；其他成员桌面自动拒绝，云端图片 10 分钟后自动销毁。</small>
        </div>
        <button id="btnTriggerShot" class="btn btn-primary" onclick="requestRemoteScreenshot()">📸 立即截屏查看</button>
      </div>
      <div id="shotStatus" style="padding:10px 12px;background:#f8fafc;border:1px solid var(--border);border-radius:8px;font-size:13px;color:#334155;">
        点击右上角「📸 立即截屏查看」，受控电脑将在约 3~6 秒内回传当前画面。
      </div>
      <div id="shotImageWrap" style="margin-top:12px;display:none;text-align:center;">
        <img id="shotImage" style="max-width:100%;border-radius:10px;border:1px solid var(--border);box-shadow:0 4px 12px rgba(0,0,0,.08);cursor:zoom-in;" onclick="window.open(this.src,'_blank')" title="点击在新标签页放大查看" />
      </div>
    </div>

    <!-- Tab: Live Processes -->
    <div id="tab-live" class="card" style="display:none;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
        <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;">
          <h4 style="margin:0;">受控账户当前正在运行的应用进程</h4>
          <select id="liveGuiFilter" onchange="renderAll()" style="font-weight:600;">
            <option value="gui" selected>🖥️ 仅带 GUI 窗口进程 (默认)</option>
            <option value="nogui">⌨️ 无 GUI 后台/命令行进程</option>
            <option value="all">全部进程</option>
          </select>
        </div>
        <button class="btn btn-outline" onclick="sendCmd('reset_usage',{})">清零今日全部累计时长</button>
      </div>
      <div id="liveContainer"></div>
    </div>

    <!-- Tab: Logs -->
    <div id="tab-logs" class="card" style="display:none;">
      <h4 style="margin:0 0 10px 0;">本机最近上报的拦截记录</h4>
      <pre id="logsPre">暂无拦截记录</pre>
    </div>
  </div>

  <!-- Discovered Apps Modal -->
  <div id="appModal" class="modal-mask">
    <div class="modal">
      <h3 style="margin:0 0 10px 0;">从受控电脑已安装应用中选择添加</h3>
      <div style="display:flex;gap:8px;margin-bottom:10px;">
        <select id="pickerGuiFilter" onchange="renderDiscoveredList()" style="font-weight:600;border-color:#93c5fd;background:#eff6ff;color:#1d4ed8;">
          <option value="gui" selected>🖥️ 带 GUI 应用 (默认)</option>
          <option value="nogui">⌨️ 不带 GUI 应用</option>
          <option value="all">全部应用</option>
        </select>
        <input type="text" id="appSearch" placeholder="输入名称或 .exe 搜索..." oninput="renderDiscoveredList()" style="flex:1;" />
      </div>
      <div id="discoveredList" style="overflow-y:auto;flex:1;border:1px solid var(--border);border-radius:8px;padding:8px;"></div>
      <div style="display:flex;justify-content:flex-end;gap:8px;margin-top:12px;">
        <button class="btn btn-outline" onclick="document.getElementById('appModal').style.display='none'">关闭</button>
      </div>
    </div>
  </div>

  <!-- Pair Modal -->
  <div id="pairModal" class="modal-mask">
    <div class="modal">
      <h3 style="margin:0 0 8px 0;">受控 Windows 电脑一键绑定命令</h3>
      <p style="color:var(--muted);font-size:13px;margin-top:0;">在受控电脑上下载最新的 <code>TimeSprout-win-x64.exe</code> 后，以管理员运行以下命令即可完成绑定并常驻后台：</p>
      <pre id="pairCmdBox"></pre>
      <div style="display:flex;justify-content:flex-end;gap:8px;margin-top:12px;">
        <button class="btn btn-outline" onclick="document.getElementById('pairModal').style.display='none'">关闭</button>
      </div>
    </div>
  </div>

<script>
const MSA_CLIENT_ID = ${safeClientId};
const MSA_TENANT = ${safeTenant};
let currentDeviceId = '';
let deviceData = null;

function b64Url(buf) {
  return btoa(String.fromCharCode(...new Uint8Array(buf))).replace(/\\+/g, '-').replace(/\\//g, '_').replace(/=+$/, '');
}

async function startMsaLogin() {
  if (!MSA_CLIENT_ID) {
    document.getElementById('originUrl').textContent = window.location.origin + '/';
    document.getElementById('setupGuide').style.display = 'block';
    document.getElementById('loginError').textContent = '尚未配置 MSA_CLIENT_ID，请按下方 4 步指引完成绑定。';
    return;
  }
  const verifierBytes = crypto.getRandomValues(new Uint8Array(32));
  const verifier = b64Url(verifierBytes);
  const challenge = b64Url(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier)));
  const state = b64Url(crypto.getRandomValues(new Uint8Array(16)));
  const nonce = b64Url(crypto.getRandomValues(new Uint8Array(16)));

  sessionStorage.setItem('pkce_verifier', verifier);
  sessionStorage.setItem('oauth_state', state);
  sessionStorage.setItem('oauth_nonce', nonce);

  const params = new URLSearchParams({
    client_id: MSA_CLIENT_ID,
    response_type: 'code',
    redirect_uri: window.location.origin + '/',
    response_mode: 'query',
    scope: 'openid profile email',
    code_challenge: challenge,
    code_challenge_method: 'S256',
    state,
    nonce,
    prompt: 'select_account'
  });
  window.location.href = 'https://login.microsoftonline.com/' + MSA_TENANT + '/oauth2/v2.0/authorize?' + params.toString();
}

async function handleOAuthCallbackIfNeeded() {
  const url = new URL(window.location.href);
  const code = url.searchParams.get('code');
  const state = url.searchParams.get('state');
  if (!code) return;

  const savedState = sessionStorage.getItem('oauth_state');
  const verifier = sessionStorage.getItem('pkce_verifier');
  const nonce = sessionStorage.getItem('oauth_nonce') || '';
  window.history.replaceState({}, document.title, '/');

  if (!savedState || state !== savedState || !verifier) {
    showLogin('OAuth 状态校验失败，请重新点击登录。');
    return;
  }

  try {
    const tokenResp = await fetch('https://login.microsoftonline.com/' + MSA_TENANT + '/oauth2/v2.0/token', {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({
        client_id: MSA_CLIENT_ID,
        grant_type: 'authorization_code',
        code,
        redirect_uri: window.location.origin + '/',
        code_verifier: verifier
      })
    });
    const tokenJson = await tokenResp.json();
    if (!tokenJson.id_token) {
      showLogin('Microsoft 令牌交换失败：' + (tokenJson.error_description || tokenJson.error || '未知错误'));
      return;
    }

    const verifyResp = await fetch('/api/auth/session', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ idToken: tokenJson.id_token, nonce })
    });
    const verifyJson = await verifyResp.json();
    if (!verifyJson.ok) {
      showLogin(verifyJson.error || '该 Microsoft 账户无权访问此控制台');
      return;
    }
  } catch (e) {
    showLogin('登录校验异常：' + e.message);
  }
}

function showLogin(errMsg) {
  document.getElementById('loginView').style.display = 'block';
  document.getElementById('consoleView').style.display = 'none';
  document.getElementById('navRight').style.display = 'none';
  if (!MSA_CLIENT_ID) {
    document.getElementById('originUrl').textContent = window.location.origin + '/';
    document.getElementById('setupGuide').style.display = 'block';
  }
  if (errMsg) document.getElementById('loginError').textContent = errMsg;
}

async function logout() {
  await fetch('/api/auth/logout', { method: 'POST' });
  showLogin('');
}

async function boot() {
  await handleOAuthCallbackIfNeeded();
  const meResp = await fetch('/api/admin/devices');
  if (meResp.status === 401 || meResp.status === 403) {
    showLogin('');
    return;
  }
  const info = await meResp.json();
  document.getElementById('loginView').style.display = 'none';
  document.getElementById('consoleView').style.display = 'block';
  document.getElementById('navRight').style.display = 'flex';
  document.getElementById('adminEmail').textContent = info.adminEmail || '';

  const sel = document.getElementById('deviceSelect');
  const devices = info.devices && info.devices.length ? info.devices : ['littlebear'];
  sel.innerHTML = devices.map(d => '<option value="' + d + '">💻 ' + d + '</option>').join('');
  currentDeviceId = devices[0];
  await refreshDevice();
}

async function switchDevice(id) {
  currentDeviceId = id;
  await refreshDevice();
}

async function refreshDevice() {
  const r = await fetch('/api/admin/state?deviceId=' + encodeURIComponent(currentDeviceId));
  if (!r.ok) return;
  deviceData = await r.json();
  renderAll();
}

function markDirty() {
  const b = document.getElementById('btnSave');
  b.textContent = '保存设置并同步到电脑 *';
}

function renderAll() {
  const pol = deviceData.policy || { enabled: true, targetUsers: [], rules: [] };
  const st = deviceData.status || {};
  document.getElementById('chkMaster').checked = pol.enabled !== false;
  document.getElementById('btnSave').textContent = '保存设置并同步到电脑';

  const badge = document.getElementById('onlineBadge');
  badge.style.display = 'inline-block';
  if (st.lastSeenUtc) {
    const secAgo = Math.max(0, Math.round((Date.now() - Date.parse(st.lastSeenUtc)) / 1000));
    const online = secAgo < 45;
    badge.className = 'badge ' + (online ? 'badge-ok' : 'badge-warn');
    badge.textContent = online ? ('在线 · ' + secAgo + '秒前同步') : ('离线 · 上次在线 ' + new Date(st.lastSeenUtc).toLocaleString());
    document.getElementById('deviceMeta').textContent = '主机名: ' + (st.hostname || currentDeviceId) + ' ｜ 本机时间: ' + (st.localTime || '-') + ' ｜ 策略版本: v' + (pol.version || 1);
  } else {
    badge.className = 'badge badge-warn';
    badge.textContent = '等待电脑首次连接';
    document.getElementById('deviceMeta').textContent = '点击右上角「+ 配对电脑命令」即可将受控电脑接入云端';
  }

  // Render Rules (filtered by GUI / non-GUI, defaulting to GUI-only)
  const discoveredByExe = new Map(((st.discoveredApps) || []).map(a => [String(a.exe || '').toLowerCase(), a.isGui !== false]));
  const ruleFilterMode = (document.getElementById('ruleGuiFilter') || {}).value || 'gui';
  const usageBySid = st.usageTodaySeconds || {};
  const visibleRules = (pol.rules || []).map((r, idx) => {
    const key = (r.processName || '').trim().toLowerCase();
    const isGui = discoveredByExe.has(key) ? discoveredByExe.get(key) : (r.isGui !== false);
    return { r, idx, key, isGui };
  }).filter(item => ruleFilterMode === 'all' || (ruleFilterMode === 'gui' ? item.isGui : !item.isGui));

  const rulesHtml = visibleRules.map(({ r, idx, key, isGui }) => {
    let usedSec = 0;
    for (const sid of (pol.targetUsers || [])) {
      if (usageBySid[sid] && usageBySid[sid][key]) usedSec += usageBySid[sid][key];
    }
    const usedMin = Math.floor(usedSec / 60);
    return '<div class="rule-row">' +
      '<label style="display:flex;align-items:center;gap:4px"><input type="checkbox" ' + (r.enabled ? 'checked' : '') + ' onchange="deviceData.policy.rules[' + idx + '].enabled=this.checked;markDirty()"/>启用</label>' +
      '<div><input type="text" value="' + esc(r.appName) + '" onchange="deviceData.policy.rules[' + idx + '].appName=this.value;markDirty()" style="width:100%;font-weight:600"/><div style="font-size:11px;color:#64748b;margin-top:2px">' + (isGui ? '🖥️ GUI · ' : '⌨️ 无GUI · ') + esc(r.processName) + '</div></div>' +
      '<div><div style="font-size:11px;color:#64748b">周一至周五</div><input type="text" value="' + esc(r.weekdaySchedule) + '" onchange="deviceData.policy.rules[' + idx + '].weekdaySchedule=this.value;markDirty()" style="width:100%"/></div>' +
      '<div><div style="font-size:11px;color:#64748b">周六至周日</div><input type="text" value="' + esc(r.weekendSchedule) + '" onchange="deviceData.policy.rules[' + idx + '].weekendSchedule=this.value;markDirty()" style="width:100%"/></div>' +
      '<div><div style="font-size:11px;color:#64748b">每日上限(分)</div><input type="number" min="0" value="' + (r.dailyLimitMinutes || 0) + '" onchange="deviceData.policy.rules[' + idx + '].dailyLimitMinutes=parseInt(this.value||0);markDirty()" style="width:100%"/></div>' +
      '<div style="font-size:12.5px">今日已用<br/><b>' + usedMin + ' 分钟</b>' + (r.bonusMinutesToday ? ' <span style="color:#059669">(+' + r.bonusMinutesToday + ')</span>' : '') + '</div>' +
      '<div style="display:flex;gap:5px;flex-wrap:wrap">' +
        '<button class="btn btn-soft" style="padding:5px 8px;font-size:12px" onclick="grantBonus(\\'' + escJs(r.processName) + '\\',15)">+15分钟</button>' +
        '<button class="btn btn-danger" style="padding:5px 8px;font-size:12px" onclick="removeRule(' + idx + ')">删除</button>' +
      '</div>' +
    '</div>';
  }).join('');
  document.getElementById('rulesContainer').innerHTML = rulesHtml || '<p style="color:var(--muted)">当前分类下暂无应用规则，可切换左上方 GUI/无GUI 筛选或点击「+ 从电脑已安装应用添加」。</p>';

  // Render Accounts
  const accs = st.accounts || [];
  if ((!pol.targetUsers || pol.targetUsers.length === 0) && accs.length > 0) {
    pol.targetUsers = accs.filter(a => !a.isAdmin).map(a => a.sid);
  }
  const targetSet = new Set((pol.targetUsers || []).map(s => s.toLowerCase()));
  const tabAccBtn = document.getElementById('tabBtnAccounts');
  if (tabAccBtn) tabAccBtn.textContent = '👤 受控登录账户 (已选 ' + targetSet.size + ' 个)';
  document.getElementById('accountsContainer').innerHTML = accs.length ? accs.map(a =>
    '<div style="display:flex;justify-content:space-between;align-items:center;padding:10px 12px;border:1px solid var(--border);border-radius:8px;">' +
      '<label style="display:flex;align-items:center;gap:8px;cursor:pointer;font-weight:600">' +
        '<input type="checkbox" class="accChk" value="' + esc(a.sid) + '" ' + (targetSet.has(a.sid.toLowerCase()) ? 'checked' : '') + ' onchange="syncTargetUsers()"/>' +
        '<span>' + esc(a.name) + (a.fullName ? ' (' + esc(a.fullName) + ')' : '') + '</span>' +
        '<span class="badge ' + (a.isAdmin ? 'badge-warn' : 'badge-ok') + '">' + (a.isAdmin ? '管理员 (可绕过限制)' : '标准用户 (防绕过已开启)') + '</span>' +
      '</label>' +
      '<button class="btn btn-outline" style="padding:5px 10px;font-size:12px" onclick="sendCmd(\\'set_account_role\\',{userSid:\\'' + escJs(a.sid) + '\\',makeStandardUser:\\'' + (a.isAdmin ? 'true' : 'false') + '\\'})">' +
        (a.isAdmin ? '远程设为标准用户' : '远程设为管理员') +
      '</button>' +
    '</div>'
  ).join('') : '<p style="color:var(--muted)">等待受控电脑同步本地账户列表...</p>';

  // Render Live Processes (filtered by GUI window vs non-GUI background, defaulting to GUI-only)
  const liveMode = (document.getElementById('liveGuiFilter') || {}).value || 'gui';
  const running = (st.runningApps || []).filter(p => liveMode === 'all' || (liveMode === 'gui' ? p.isGui !== false : p.isGui === false));
  document.getElementById('liveContainer').innerHTML = running.length ? running.map(p =>
    '<div style="display:flex;justify-content:space-between;align-items:center;padding:8px 12px;border-bottom:1px solid var(--border);">' +
      '<div><b>' + (p.isGui !== false ? '🖥️ ' : '⌨️ ') + esc(p.exe) + '</b> ' + (p.title ? '<span style="color:#64748b">(' + esc(p.title) + ')</span>' : '') + ' <small style="color:#94a3b8">用户: ' + esc(p.userName) + ' | PID: ' + p.pid + '</small></div>' +
      '<div style="display:flex;gap:6px">' +
        '<button class="btn btn-soft" style="padding:4px 8px;font-size:12px" onclick="quickAddFromLive(\\'' + escJs(p.exe) + '\\',' + (p.isGui !== false) + ')">加入时段管控</button>' +
        '<button class="btn btn-danger" style="padding:4px 8px;font-size:12px" onclick="sendCmd(\\'kill_process\\',{pid:\\'' + p.pid + '\\',processName:\\'' + escJs(p.exe) + '\\'})">立即关闭</button>' +
      '</div>' +
    '</div>'
  ).join('') : '<p style="color:var(--muted)">当前筛选条件下没有正在运行的应用进程（可切换上方筛选查看后台无界面进程）。</p>';

  // Render Logs
  document.getElementById('logsPre').textContent = (st.recentLogs && st.recentLogs.length) ? st.recentLogs.join('\\n') : '暂无拦截记录';
}

function syncTargetUsers() {
  deviceData.policy.targetUsers = [...document.querySelectorAll('.accChk:checked')].map(x => x.value);
  const tabAccBtn = document.getElementById('tabBtnAccounts');
  if (tabAccBtn) tabAccBtn.textContent = '👤 受控登录账户 (已选 ' + deviceData.policy.targetUsers.length + ' 个)';
  markDirty();
}

function removeRule(idx) {
  deviceData.policy.rules.splice(idx, 1);
  markDirty();
  renderAll();
}

function addBlankRule() {
  const exe = prompt('请输入进程文件名（如 game.exe）：');
  if (!exe) return;
  const clean = exe.trim().toLowerCase().endsWith('.exe') ? exe.trim().toLowerCase() : (exe.trim().toLowerCase() + '.exe');
  deviceData.policy.rules.unshift({
    appName: clean.replace(/\\.exe$/i, ''),
    processName: clean,
    enabled: true,
    weekdaySchedule: '18:00-20:30',
    weekendSchedule: '09:30-11:30, 15:00-20:30',
    dailyLimitMinutes: 0
  });
  markDirty();
  renderAll();
}

function quickAddFromLive(exe, isGui) {
  const exists = (deviceData.policy.rules || []).find(r => r.processName.toLowerCase() === exe.toLowerCase());
  if (!exists) {
    deviceData.policy.rules.unshift({
      appName: exe.replace(/\\.exe$/i, ''),
      processName: exe,
      isGui: isGui !== false,
      enabled: true,
      weekdaySchedule: '18:00-20:30',
      weekendSchedule: '09:30-11:30, 15:00-20:30',
      dailyLimitMinutes: 60
    });
  } else {
    exists.enabled = true;
  }
  markDirty();
  switchTab('rules', document.getElementById('tabBtnRules'));
  renderAll();
}

function applyPreset(wd, we) {
  for (const r of (deviceData.policy.rules || [])) {
    r.enabled = true;
    r.weekdaySchedule = wd;
    r.weekendSchedule = we;
  }
  markDirty();
  renderAll();
}

function openAppPicker() {
  document.getElementById('appModal').style.display = 'flex';
  renderDiscoveredList();
}

function renderDiscoveredList() {
  const kw = (document.getElementById('appSearch').value || '').toLowerCase();
  const mode = (document.getElementById('pickerGuiFilter') || {}).value || 'gui';
  const allApps = (deviceData.status && deviceData.status.discoveredApps) || [];
  const list = allApps
    .filter(a => mode === 'all' || (mode === 'gui' ? a.isGui !== false : a.isGui === false))
    .filter(a => !kw || (a.name + ' ' + a.exe).toLowerCase().includes(kw));
  document.getElementById('discoveredList').innerHTML = list.length ? list.map(a =>
    '<div style="display:flex;justify-content:space-between;align-items:center;padding:7px 8px;border-bottom:1px solid #f1f5f9;">' +
      '<span>' + (a.isGui !== false ? '🖥️ ' : '⌨️ ') + '<b>' + esc(a.name) + '</b> <small style="color:#64748b">(' + esc(a.exe) + ')</small></span>' +
      '<button class="btn btn-soft" style="padding:4px 10px;font-size:12px" onclick="pickDiscovered(\\'' + escJs(a.name) + '\\',\\'' + escJs(a.exe) + '\\',' + (a.isGui !== false) + ')">添加</button>' +
    '</div>'
  ).join('') : '<p style="color:var(--muted);padding:8px">当前分类下暂无匹配的已安装应用</p>';
}

function pickDiscovered(name, exe, isGui) {
  const exists = (deviceData.policy.rules || []).find(r => r.processName.toLowerCase() === exe.toLowerCase());
  if (!exists) {
    deviceData.policy.rules.unshift({
      appName: name,
      processName: exe,
      isGui: isGui !== false,
      enabled: true,
      weekdaySchedule: '18:00-20:30',
      weekendSchedule: '09:30-11:30, 15:00-20:30',
      dailyLimitMinutes: 0
    });
  } else {
    exists.enabled = true;
  }
  document.getElementById('appModal').style.display = 'none';
  markDirty();
  renderAll();
}

async function savePolicy() {
  deviceData.policy.enabled = document.getElementById('chkMaster').checked;
  if (deviceData.policy.enabled && (!deviceData.policy.targetUsers || deviceData.policy.targetUsers.length === 0)) {
    if (!confirm('当前未勾选任何需要守护的 Windows 登录账户，确定继续保存吗？')) return;
  }
  const r = await fetch('/api/admin/policy?deviceId=' + encodeURIComponent(currentDeviceId), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(deviceData.policy)
  });
  const j = await r.json();
  if (!j.ok) { alert('保存失败：' + j.error); return; }
  deviceData.policy = j.policy;
  renderAll();
  alert('策略已保存到云端！受控电脑将在数秒内自动同步生效。');
}

async function grantBonus(processName, minutes) {
  const r = await fetch('/api/admin/bonus?deviceId=' + encodeURIComponent(currentDeviceId), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ processName, minutes })
  });
  const j = await r.json();
  if (j.ok) {
    deviceData.policy = j.policy;
    renderAll();
    alert('已临时放行 ' + minutes + ' 分钟！');
  }
}

async function sendCmd(type, payload) {
  const r = await fetch('/api/admin/command?deviceId=' + encodeURIComponent(currentDeviceId), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ type, payload })
  });
  const j = await r.json();
  if (j.ok) alert('远程指令已下发，将在数秒内由受控电脑执行！');
}

async function showPairModal() {
  const r = await fetch('/api/admin/pair-info');
  const j = await r.json();
  document.getElementById('pairCmdBox').textContent =
    '.\\\\TimeSprout-win-x64.exe --install --server "' + window.location.origin + '" --token "' + (j.agentTokenHint || '<YOUR_AGENT_API_TOKEN>') + '"';
  document.getElementById('pairModal').style.display = 'flex';
}

function jumpAndCaptureScreenshot() {
  switchTab('screen', document.getElementById('tabBtnScreen'));
  requestRemoteScreenshot();
}

async function requestRemoteScreenshot() {
  const btn = document.getElementById('btnTriggerShot');
  const statusEl = document.getElementById('shotStatus');
  const wrapEl = document.getElementById('shotImageWrap');
  const imgEl = document.getElementById('shotImage');
  btn.disabled = true;
  btn.textContent = '⏳ 正在请求截屏...';
  statusEl.textContent = '已向受控电脑发送截屏请求，正在等待电脑回传画面（约需 3~6 秒）...';

  try {
    const reqResp = await fetch('/api/admin/request-screenshot?deviceId=' + encodeURIComponent(currentDeviceId), { method: 'POST' });
    const reqJson = await reqResp.json();
    const reqTime = Date.parse(reqJson.requestedAtUtc || new Date().toISOString()) - 1500;

    for (let i = 0; i < 10; i++) {
      await new Promise(res => setTimeout(res, 1500));
      const pollResp = await fetch('/api/admin/screenshot?deviceId=' + encodeURIComponent(currentDeviceId));
      if (!pollResp.ok) continue;
      const pollJson = await pollResp.json();
      const shot = pollJson.screenshot;
      if (shot && shot.capturedAtUtc && Date.parse(shot.capturedAtUtc) >= reqTime) {
        statusEl.textContent = '[' + (shot.localTime || new Date(shot.capturedAtUtc).toLocaleString()) + '] ' + (shot.statusMessage || '');
        if (shot.ok && shot.imageDataUrl) {
          imgEl.src = shot.imageDataUrl;
          wrapEl.style.display = 'block';
        } else {
          wrapEl.style.display = 'none';
        }
        return;
      }
    }
    statusEl.textContent = '等待截屏回传超时（请确认受控电脑当前在线，稍后可重试）。';
  } catch (e) {
    statusEl.textContent = '请求截屏异常：' + e.message;
  } finally {
    btn.disabled = false;
    btn.textContent = '📸 立即截屏查看';
  }
}

function switchTab(name, btn) {
  for (const id of ['rules', 'accounts', 'screen', 'live', 'logs']) {
    document.getElementById('tab-' + id).style.display = (id === name) ? 'block' : 'none';
  }
  document.querySelectorAll('.tab').forEach(t => t.classList.remove('active'));
  if (btn) btn.classList.add('active');
}

function esc(s) {
  return String(s || '').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
}
function escJs(s) {
  return String(s || '').replace(/\\\\/g,'\\\\\\\\').replace(/'/g,"\\\\'");
}

boot();
</script>
</body>
</html>`;
}
