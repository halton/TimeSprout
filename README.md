# 🌱 时光芽 · TimeSprout

> **守护儿童健康用网，让时间长出好习惯**  
> *Healthy Screen Habits & Mindful Time Companion for Kids on Windows, Powered by Cloudflare & Microsoft Account (MSA)*

**时光芽（TimeSprout）** 是一款专为家庭打造的 Windows 跨登录账户儿童健康用网与时间管理工具。采用 **「Cloudflare 云端 MSA 网页控制台 + 极轻量 Windows 单文件守护端」** 混合架构：家长在手机、平板或任意外部网络登录自己的 **Microsoft 账户（MSA）** 即可随时管理孩子电脑上各应用的允许使用时段与每日健康时长；受控电脑即使切换登录账户、重启或断网，也能持续温和地守护孩子的屏幕时间。

---

## ✨ 核心特性

- **☁️ 云端随时随地网页控制（`sprout.ciyuanllm.net`）**：基于 Cloudflare Workers + KV 零服务器成本部署，家长在外用手机 5G 也能随时查看今日用机时长、修改允许时段、一键给孩子 **「+15 分钟临时加时」** 或远程关闭超时应用。
- **🔐 严格的 Microsoft 账户（MSA）OAuth 2.0 登录鉴权**：
  - 原生内置 **Microsoft Identity Platform OAuth 2.0 Authorization Code + PKCE** 登录流程；
  - 服务端使用 Web Crypto API 对微软官方 JWKS 公钥进行 **RS256 数字签名校验**，并严格匹配家长授权邮箱白名单（`ALLOWED_MSA_EMAILS`）；
  - 同时兼容 **Cloudflare Zero Trust (Access)** 微软身份源。
- **👨‍👩‍👧 跨 Windows 登录账户实时生效 & 防绕过保护**：
  - Windows 守护端以 `NT AUTHORITY\SYSTEM` 系统级任务静默运行，配置与凭证目录仅 `SYSTEM` 与 `Administrators` 可读写；
  - 支持精确到每个 Windows 登录账户（本地账户与微软账户均支持）独立勾选管控，并提供一键安全切换受控账户为 **「标准用户」**（防止绕过本地管控及确保微软家庭安全生效）。
- **⏰ 灵活的时间段与每日时长配额**：
  - 支持区分 **周一至周五** 与 **周六至周日** 多时间段配置（如 `18:00-20:30`、`09:30-11:30, 15:00-17:30`、跨零点时段、`禁止`、`全天`）；
  - 支持设置每日累计分钟上限、远程临时加时放行，到点发送温和护眼提醒；
  - 断网自动降级使用本地加密缓存策略，并内置本机 PIN 码网页端（`http://localhost:8765`）与 WPF 桌面配置端双兜底。
- **🚀 GitHub Actions 自动测试与单文件二进制发布**：
  - 推送 `v*` 标签或手动触发 Workflow 自动运行 xUnit + Worker 单元测试，并编译发布零依赖单文件 `TimeSprout-win-x64.exe`、`TimeSprout-win-arm64.exe` 与 `SHA256SUMS.txt` 至 GitHub Releases。

---

## 🏗️ 目录结构

```text
TimeSprout/
├── agent/                  # Windows .NET 8 单文件客户端（SYSTEM 守护引擎 + 云同步 + 本地 Web + WPF 面板）
├── agent.tests/            # xUnit 自动化单元测试（时段解析、配额与加时计算、PIN 哈希校验）
├── cloud/                  # Cloudflare Worker + KV 云端 MSA 网页应用（默认绑定 sprout.ciyuanllm.net）
├── scripts/
│   └── deploy-cloudflare.ps1  # 一键创建 KV、写入 MSA 密钥并部署至 Cloudflare 子域名
└── .github/workflows/
    ├── release.yml         # 自动测试并构建发布 Windows 单文件 .exe 到 GitHub Releases
    └── deploy-cloud.yml    # main 分支变更自动部署 Cloudflare Worker
```

---

## 🚀 快速开始

### 第一步：部署云端 MSA 网页控制台（`sprout.ciyuanllm.net`）

1. **获取微软 MSA 登录 Client ID（仅需 1 分钟，永久有效无需密钥轮换）**：
   - 打开 [Azure 应用注册](https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade) → 点击 **新注册**；
   - **名称**：`TimeSprout`；
   - **受支持的账户类型**：选择 *「任何组织目录中的账户和个人 Microsoft 账户」* 或 *「仅个人 Microsoft 账户」*；
   - **重定向 URI**：平台选择 **单页应用程序 (SPA)**，填写 `https://sprout.ciyuanllm.net/`；
   - 注册完成后复制页面上的 **应用程序(客户端) ID**。

2. **一键部署到你的 Cloudflare 子域名**：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\deploy-cloudflare.ps1 -CustomDomain "sprout.ciyuanllm.net"
   ```
   向导会自动引导登录 Cloudflare、创建并绑定 `GUARD_KV`、设置你的家长 MSA 邮箱白名单与 Client ID、自动生成设备同步 Token，并输出一行受控电脑绑定命令。

---

### 第二步：在受控 Windows 电脑安装守护端

从 GitHub Releases 下载最新的 **`TimeSprout-win-x64.exe`**（或本地编译），在管理员终端执行上面输出的绑定命令即可：

```powershell
.\TimeSprout-win-x64.exe --install --server "https://sprout.ciyuanllm.net" --token "<你的设备同步Token>"
```

也可以直接双击 **`TimeSprout-win-x64.exe`**（或桌面生成的 **「时光芽 TimeSprout」** 快捷方式）打开本机图形配置面板。

---

## 🛠️ 本地开发与测试

```powershell
# 1. 运行 Windows 客户端单元测试与单文件发布构建
dotnet test TimeSprout.sln -c Release
dotnet publish agent/TimeSprout.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts

# 2. 运行 Cloudflare 云端 MSA 鉴权与同步单元测试
cd cloud
npm install
npm test
```

---

## 📄 开源协议

[MIT License](./LICENSE)
