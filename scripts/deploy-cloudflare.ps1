param(
    [Parameter(Mandatory = $false)]
    [string]$CustomDomain = "sprout.ciyuanllm.net",

    [Parameter(Mandatory = $false)]
    [string]$AllowedMsaEmail = "",

    [Parameter(Mandatory = $false)]
    [string]$MsaClientId = ""
)

$ErrorActionPreference = "Stop"
$cloudDir = Join-Path $PSScriptRoot "..\cloud"
Set-Location $cloudDir

Write-Host "=== 🌱 时光芽 TimeSprout · Cloudflare 云端一键部署向导 ===" -ForegroundColor Cyan

if (-not (Test-Path "node_modules")) {
    Write-Host "1. 安装前端与 Wrangler 依赖..." -ForegroundColor Yellow
    npm install
}

Write-Host "2. 检查 Cloudflare 登录状态..." -ForegroundColor Yellow
npx wrangler whoami 2>$null
if ($LASTEXITCODE -ne 0) {
    Write-Host "请在弹出的浏览器窗口中登录你的 Cloudflare 账户 (管理 ciyuanllm.net)..." -ForegroundColor Cyan
    npx wrangler login
}

$wranglerPath = Join-Path $cloudDir "wrangler.toml"
$wranglerText = [System.IO.File]::ReadAllText($wranglerPath, [System.Text.Encoding]::UTF8)

if ($CustomDomain -and $CustomDomain -ne "sprout.ciyuanllm.net") {
    $wranglerText = $wranglerText.Replace("sprout.ciyuanllm.net", $CustomDomain)
    [System.IO.File]::WriteAllText($wranglerPath, $wranglerText, (New-Object System.Text.UTF8Encoding($false)))
}

if ($wranglerText -notmatch '(?m)^id\s*=\s*"[0-9a-f]{20,}"') {
    Write-Host "3. 自动创建 Cloudflare KV 命名空间 (GUARD_KV)..." -ForegroundColor Yellow
    $kvOut = npx wrangler kv namespace create GUARD_KV 2>&1 | Out-String
    if ($kvOut -match 'id\s*=\s*"([0-9a-f]+)"') {
        $kvId = $Matches[1]
        $kvBlock = "`r`n[[kv_namespaces]]`r`nbinding = `"GUARD_KV`"`r`nid = `"$kvId`"`r`n"
        $wranglerText = $wranglerText + $kvBlock
        [System.IO.File]::WriteAllText($wranglerPath, $wranglerText, (New-Object System.Text.UTF8Encoding($false)))
        Write-Host "已绑定 KV Namespace ID: $kvId" -ForegroundColor Green
    } else {
        Write-Warning "未能自动解析 KV ID，如已存在请手动检查 wrangler.toml。输出：$kvOut"
    }
}

function Set-WorkerSecret([string]$Name, [string]$Value) {
    $Value | npx wrangler secret put $Name | Out-Null
    Write-Host "已安全写入 Worker Secret: $Name" -ForegroundColor Green
}

if (-not $AllowedMsaEmail) {
    $AllowedMsaEmail = Read-Host "请输入允许登录控制的家长 Microsoft 账户邮箱 (MSA，多个用逗号分隔)"
}
if ($AllowedMsaEmail) {
    Set-WorkerSecret "ALLOWED_MSA_EMAILS" $AllowedMsaEmail.Trim()
}

if (-not $MsaClientId) {
    $MsaClientId = Read-Host "请输入 Azure 应用注册(SPA)的客户端 ID (MSA_CLIENT_ID，重定向 URI 为 https://$CustomDomain/)"
}
if ($MsaClientId) {
    Set-WorkerSecret "MSA_CLIENT_ID" $MsaClientId.Trim()
}

# Generate cryptographically random SESSION_SECRET and AGENT_API_TOKEN
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$sessBytes = New-Object byte[] 32; $rng.GetBytes($sessBytes)
$agentBytes = New-Object byte[] 24; $rng.GetBytes($agentBytes)
$sessionSecret = [BitConverter]::ToString($sessBytes).Replace("-", "").ToLowerInvariant()
$agentToken    = "ts_" + [BitConverter]::ToString($agentBytes).Replace("-", "").ToLowerInvariant()

Set-WorkerSecret "SESSION_SECRET" $sessionSecret
Set-WorkerSecret "AGENT_API_TOKEN" $agentToken

Write-Host "4. 正在部署 Worker 并自动绑定子域名 https://$CustomDomain ..." -ForegroundColor Yellow
npx wrangler deploy

Write-Host "`n✅ 云端部署完成！" -ForegroundColor Green
Write-Host "🌐 云端 MSA 网页控制台：https://$CustomDomain" -ForegroundColor Cyan
Write-Host "💻 本机绑定命令（在受控 Windows 电脑以管理员运行）：" -ForegroundColor Cyan
Write-Host "   C:\ProgramData\TimeSprout\TimeSprout.exe --install --server `"https://$CustomDomain`" --token `"$agentToken`"" -ForegroundColor White
