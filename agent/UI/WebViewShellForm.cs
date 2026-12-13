using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using TimeSprout.Core;

namespace TimeSprout.UI;

public sealed class WebViewShellForm : Form
{
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private readonly Button _btnCloud = new();
    private readonly Button _btnLocal = new();
    private readonly Label _lblStatus = new();
    private readonly string _cloudUrl;
    private readonly string _localUrl;

    public WebViewShellForm()
    {
        var pubInfo = StateStore.ReadJson<Dictionary<string, System.Text.Json.JsonElement>>(Path.Combine(StateStore.BaseDir, "public_info.json"));
        string? cfgUrl = pubInfo is not null && pubInfo.TryGetValue("cloudServerUrl", out var cu) ? cu.GetString() : null;
        int cfgPort = pubInfo is not null && pubInfo.TryGetValue("localWebPort", out var lp) && lp.TryGetInt32(out int pVal) ? pVal : 8765;

        _cloudUrl = string.IsNullOrWhiteSpace(cfgUrl)
            ? "https://sprout.ciyuanllm.net/"
            : cfgUrl.TrimEnd('/') + "/";
        int port = cfgPort is > 0 and < 65536 ? cfgPort : 8765;
        _localUrl = $"http://127.0.0.1:{port}/";

        Text = "🌱 时光芽 TimeSprout — 儿童健康用网与时间守护控制台";
        Width = 1180;
        Height = 800;
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(15, 23, 42);

        try
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath);
        }
        catch { }

        var topBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = Color.FromArgb(15, 23, 42),
            Padding = new Padding(12, 6, 12, 6)
        };

        StyleNavButton(_btnCloud, "☁️ 云端 MSA 控制台 (推荐)", active: true);
        _btnCloud.Location = new Point(12, 6);
        _btnCloud.Click += (_, _) => NavigateMode(isCloud: true);

        StyleNavButton(_btnLocal, "💻 本机应急控制台 (PIN)", active: false);
        _btnLocal.Location = new Point(_btnCloud.Right + 8, 6);
        _btnLocal.Click += (_, _) => NavigateMode(isCloud: false);

        var btnRefresh = new Button
        {
            Text = "🔄 刷新",
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(30, 41, 59),
            Font = new Font("Microsoft YaHei UI", 9F),
            Location = new Point(_btnLocal.Right + 8, 6),
            Cursor = Cursors.Hand
        };
        btnRefresh.FlatAppearance.BorderSize = 0;
        btnRefresh.Click += (_, _) =>
        {
            try { _webView.Reload(); } catch { }
            RefreshServiceBadge();
        };

        _lblStatus.AutoSize = true;
        _lblStatus.ForeColor = Color.FromArgb(148, 163, 184);
        _lblStatus.Font = new Font("Microsoft YaHei UI", 9F);
        _lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _lblStatus.Location = new Point(Width - 360, 12);

        topBar.Controls.Add(_btnCloud);
        topBar.Controls.Add(_btnLocal);
        topBar.Controls.Add(btnRefresh);
        topBar.Controls.Add(_lblStatus);
        topBar.Resize += (_, _) =>
        {
            _lblStatus.Location = new Point(Math.Max(btnRefresh.Right + 16, topBar.ClientSize.Width - _lblStatus.Width - 16), 12);
        };

        Controls.Add(_webView);
        Controls.Add(topBar);

        Load += async (_, _) => await InitializeWebViewAsync();
    }

    private async Task InitializeWebViewAsync()
    {
        RefreshServiceBadge();
        try
        {
            string userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TimeSprout",
                "WebView2");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await _webView.EnsureCoreWebView2Async(env);
            _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            NavigateMode(isCloud: true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"初始化 WebView2 组件失败：{ex.Message}\n将为您在系统默认浏览器中打开控制台。",
                "时光芽 TimeSprout",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            Process.Start(new ProcessStartInfo(_cloudUrl) { UseShellExecute = true });
            Close();
        }
    }

    private void NavigateMode(bool isCloud)
    {
        StyleNavButton(_btnCloud, "☁️ 云端 MSA 控制台 (推荐)", active: isCloud);
        StyleNavButton(_btnLocal, "💻 本机应急控制台 (PIN)", active: !isCloud);
        string target = isCloud ? _cloudUrl : _localUrl;
        if (_webView.CoreWebView2 is not null)
        {
            _webView.CoreWebView2.Navigate(target);
        }
    }

    private void RefreshServiceBadge()
    {
        _lblStatus.Text = $"本机守护服务：{ServiceInstaller.GetServiceStatusSummary()}";
    }

    private static void StyleNavButton(Button btn, string text, bool active)
    {
        btn.Text = text;
        btn.AutoSize = true;
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 0;
        btn.Font = new Font("Microsoft YaHei UI", 9F, active ? FontStyle.Bold : FontStyle.Regular);
        btn.ForeColor = Color.White;
        btn.BackColor = active ? Color.FromArgb(37, 99, 235) : Color.FromArgb(30, 41, 59);
        btn.Cursor = Cursors.Hand;
        btn.Padding = new Padding(6, 2, 6, 2);
    }
}
