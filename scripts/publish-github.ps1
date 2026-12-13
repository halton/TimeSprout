param(
    [string]$RepoName = "TimeSprout",
    [string]$Tag = "v1.0.0",
    [switch]$Private
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$ghExe = "C:\Program Files\GitHub CLI\gh.exe"
if (-not (Test-Path $ghExe)) {
    $ghCmd = Get-Command gh -ErrorAction SilentlyContinue
    if ($ghCmd) { $ghExe = $ghCmd.Source } else { throw "未找到 GitHub CLI (gh)，请先安装 GitHub.cli" }
}

Write-Host "=== 🌱 时光芽 TimeSprout · GitHub 仓库创建与自动发版向导 ===" -ForegroundColor Cyan

& $ghExe auth status 2>$null
if ($LASTEXITCODE -ne 0) {
    Write-Host "正在打开浏览器登录 GitHub（含 workflow 流水线权限）..." -ForegroundColor Yellow
    & $ghExe auth login --hostname github.com --git-protocol https --scopes "repo,workflow" --web
}

$visFlag = if ($Private) { "--private" } else { "--public" }
$remoteUrl = git remote get-url origin 2>$null
if (-not $remoteUrl) {
    Write-Host "正在创建 GitHub 仓库 $RepoName 并推送 main 分支..." -ForegroundColor Yellow
    & $ghExe repo create $RepoName $visFlag --source . --remote origin --description "🌱 时光芽 TimeSprout — 守护儿童健康用网与时间的 Windows 跨账户工具（支持 Cloudflare MSA 云端网页控制与自动二进制发布）" --push
} else {
    Write-Host "正在推送 main 分支到 $remoteUrl ..." -ForegroundColor Yellow
    git push -u origin main
}

if ($Tag) {
    $existingTag = git tag -l $Tag
    if (-not $existingTag) {
        git tag -a $Tag -m "Release $Tag"
    }
    Write-Host "正在推送版本标签 $Tag（将自动触发 GitHub Actions 编译发布 Windows 单文件 .exe 到 Releases）..." -ForegroundColor Yellow
    git push origin $Tag
}

Write-Host "`n✅ 已推送完成！GitHub Actions 正在自动构建并发布单文件二进制程序到 Releases。" -ForegroundColor Green
& $ghExe repo view --web
