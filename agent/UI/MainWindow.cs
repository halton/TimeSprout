using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TimeSprout.Core;
using TimeSprout.Models;

namespace TimeSprout.UI;

public sealed class RuleRowVm : INotifyPropertyChanged
{
    private bool _enabled;
    private string _appName = "";
    private string _processName = "";
    private string _weekdaySchedule = "18:00-20:30";
    private string _weekendSchedule = "09:00-20:30";
    private int _dailyLimitMinutes;

    public bool Enabled { get => _enabled; set { _enabled = value; Notify(nameof(Enabled)); } }
    public string AppName { get => _appName; set { _appName = value; Notify(nameof(AppName)); } }
    public string ProcessName { get => _processName; set { _processName = value; Notify(nameof(ProcessName)); } }
    public string WeekdaySchedule { get => _weekdaySchedule; set { _weekdaySchedule = value; Notify(nameof(WeekdaySchedule)); } }
    public string WeekendSchedule { get => _weekendSchedule; set { _weekendSchedule = value; Notify(nameof(WeekendSchedule)); } }
    public int DailyLimitMinutes { get => _dailyLimitMinutes; set { _dailyLimitMinutes = Math.Max(0, value); Notify(nameof(DailyLimitMinutes)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class AccountRowVm : INotifyPropertyChanged
{
    private bool _selected;
    private bool _isAdmin;
    public string Sid { get; init; } = "";
    public string Name { get; init; } = "";
    public string FullName { get; init; } = "";
    public bool Selected { get => _selected; set { _selected = value; Notify(nameof(Selected)); } }
    public bool IsAdmin { get => _isAdmin; set { _isAdmin = value; Notify(nameof(IsAdmin)); Notify(nameof(Label)); } }
    public string Label => $"{Name}{(string.IsNullOrWhiteSpace(FullName) ? "" : $" ({FullName})")}  —  {(IsAdmin ? "管理员 (建议切换为标准用户)" : "标准用户 (防绕过已生效)")}";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class MainWindow : Window
{
    private readonly CheckBox _chkEnabled = new() { Content = "启用应用可用时段管控总开关", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _txtServiceStatus = new() { FontSize = 12, Foreground = Brushes.DimGray, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _txtCloudUrl = new() { Width = 280, Padding = new Thickness(6, 4, 6, 4) };
    private readonly PasswordBox _txtCloudToken = new() { Width = 210, Padding = new Thickness(6, 4, 6, 4) };
    private readonly PasswordBox _txtLocalPin = new() { Width = 120, Padding = new Thickness(6, 4, 6, 4) };
    private readonly ListBox _lstAccounts = new() { MaxHeight = 95, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly DataGrid _gridRules = new() { AutoGenerateColumns = false, CanUserAddRows = false, RowHeight = 31 };

    private readonly ObservableCollection<AccountRowVm> _accounts = new();
    private readonly ObservableCollection<RuleRowVm> _rules = new();

    public MainWindow()
    {
        Title = "时光芽 TimeSprout — 儿童健康用网与时间守护（支持云端 MSA 网页控制 & 跨登录账户）";
        Width = 1080;
        Height = 740;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;
        Background = new SolidColorBrush(Color.FromRgb(244, 246, 250));

        BuildLayout();
        LoadAll();
    }

    private void BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 0. Header
        var headerCard = CreateCard();
        var headerDock = new DockPanel();
        var btnOpenCloud = CreateButton("打开云端 MSA 控制台", isPrimary: false);
        btnOpenCloud.Click += (_, _) =>
        {
            string url = string.IsNullOrWhiteSpace(_txtCloudUrl.Text) ? "https://sprout.ciyuanllm.net" : _txtCloudUrl.Text.Trim();
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        };
        var btnOpenLocalWeb = CreateButton("打开本机网页控制台", isPrimary: false);
        btnOpenLocalWeb.Margin = new Thickness(8, 0, 0, 0);
        btnOpenLocalWeb.Click += (_, _) =>
        {
            var s = StateStore.LoadAgentSettings();
            Process.Start(new ProcessStartInfo($"http://localhost:{s.LocalWebPort}") { UseShellExecute = true });
        };

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        rightBtns.Children.Add(btnOpenCloud);
        rightBtns.Children.Add(btnOpenLocalWeb);
        DockPanel.SetDock(rightBtns, Dock.Right);
        headerDock.Children.Add(rightBtns);

        var titleStack = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock { Text = "🌱 时光芽 TimeSprout · 儿童健康用网与时间守护", FontSize = 17, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 16, 0) });
        titleRow.Children.Add(_chkEnabled);
        titleStack.Children.Add(titleRow);
        titleStack.Children.Add(_txtServiceStatus);
        headerDock.Children.Add(titleStack);
        headerCard.Child = headerDock;
        Grid.SetRow(headerCard, 0);
        root.Children.Add(headerCard);

        // 1. Cloud & Web Control Config Card
        var cloudCard = CreateCard();
        var cloudWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        cloudWrap.Children.Add(new TextBlock { Text = "云端域名 (Cloudflare)：", VerticalAlignment = VerticalAlignment.Center });
        cloudWrap.Children.Add(_txtCloudUrl);
        cloudWrap.Children.Add(new TextBlock { Text = "  设备同步 Token：", VerticalAlignment = VerticalAlignment.Center });
        cloudWrap.Children.Add(_txtCloudToken);
        cloudWrap.Children.Add(new TextBlock { Text = "  本机网页 PIN(留空不改)：", VerticalAlignment = VerticalAlignment.Center });
        cloudWrap.Children.Add(_txtLocalPin);
        cloudCard.Child = cloudWrap;
        Grid.SetRow(cloudCard, 1);
        root.Children.Add(cloudCard);

        // 2. Accounts Card
        var accCard = CreateCard();
        var accDock = new DockPanel();
        var btnToggleRole = CreateButton("切换高亮账户类型 (标准用户 ⇄ 管理员)", isPrimary: false);
        btnToggleRole.VerticalAlignment = VerticalAlignment.Center;
        btnToggleRole.Click += OnToggleAccountRole;
        DockPanel.SetDock(btnToggleRole, Dock.Right);
        accDock.Children.Add(btnToggleRole);

        var accLeft = new StackPanel();
        accLeft.Children.Add(new TextBlock { Text = "1. 勾选需要生效的 Windows 登录账户：", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var factory = new FrameworkElementFactory(typeof(CheckBox));
        factory.SetBinding(CheckBox.IsCheckedProperty, new Binding(nameof(AccountRowVm.Selected)) { Mode = BindingMode.TwoWay });
        factory.SetBinding(ContentControl.ContentProperty, new Binding(nameof(AccountRowVm.Label)));
        factory.SetValue(MarginProperty, new Thickness(2, 2, 2, 2));
        _lstAccounts.ItemTemplate = new DataTemplate { VisualTree = factory };
        _lstAccounts.ItemsSource = _accounts;
        accLeft.Children.Add(_lstAccounts);
        accDock.Children.Add(accLeft);
        accCard.Child = accDock;
        Grid.SetRow(accCard, 2);
        root.Children.Add(accCard);

        // 3. Rules DataGrid Card
        var rulesCard = CreateCard();
        var rulesGrid = new Grid();
        rulesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rulesGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var btnScanAdd = CreateButton("+ 扫描本机已安装应用添加", isPrimary: false);
        btnScanAdd.Click += OnScanAddApps;
        var btnBrowse = CreateButton("+ 浏览选择 .exe", isPrimary: false);
        btnBrowse.Margin = new Thickness(6, 0, 0, 0);
        btnBrowse.Click += OnBrowseExe;
        var btnDel = CreateButton("删除选中行", isPrimary: false);
        btnDel.Margin = new Thickness(6, 0, 14, 0);
        btnDel.Click += (_, _) =>
        {
            foreach (var r in _gridRules.SelectedItems.Cast<RuleRowVm>().ToList()) _rules.Remove(r);
        };
        var btnEvening = CreateButton("预设：平日18:00-20:30 + 周末", isPrimary: false);
        btnEvening.Click += (_, _) =>
        {
            foreach (var r in _gridRules.SelectedItems.Cast<RuleRowVm>())
            {
                r.Enabled = true; r.WeekdaySchedule = "18:00-20:30"; r.WeekendSchedule = "09:00-11:30, 15:00-20:30";
            }
        };

        toolbar.Children.Add(btnScanAdd);
        toolbar.Children.Add(btnBrowse);
        toolbar.Children.Add(btnDel);
        toolbar.Children.Add(btnEvening);
        Grid.SetRow(toolbar, 0);
        rulesGrid.Children.Add(toolbar);

        _gridRules.Columns.Add(new DataGridCheckBoxColumn { Header = "启用限制", Binding = new Binding(nameof(RuleRowVm.Enabled)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 75 });
        _gridRules.Columns.Add(new DataGridTextColumn { Header = "应用名称", Binding = new Binding(nameof(RuleRowVm.AppName)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 160 });
        _gridRules.Columns.Add(new DataGridTextColumn { Header = "进程文件名 (.exe)", Binding = new Binding(nameof(RuleRowVm.ProcessName)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 175 });
        _gridRules.Columns.Add(new DataGridTextColumn { Header = "周一至周五允许时段", Binding = new Binding(nameof(RuleRowVm.WeekdaySchedule)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _gridRules.Columns.Add(new DataGridTextColumn { Header = "周六至周日允许时段", Binding = new Binding(nameof(RuleRowVm.WeekendSchedule)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _gridRules.Columns.Add(new DataGridTextColumn { Header = "每日上限(分钟,0不限)", Binding = new Binding(nameof(RuleRowVm.DailyLimitMinutes)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 145 });
        _gridRules.ItemsSource = _rules;
        Grid.SetRow(_gridRules, 1);
        rulesGrid.Children.Add(_gridRules);
        rulesCard.Child = rulesGrid;
        Grid.SetRow(rulesCard, 3);
        root.Children.Add(rulesCard);

        // 4. Footer
        var footer = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var btnSave = CreateButton("保存配置并安装/更新后台服务", isPrimary: true);
        btnSave.Padding = new Thickness(22, 8, 22, 8);
        btnSave.Click += OnSaveAndApply;
        DockPanel.SetDock(btnSave, Dock.Right);
        footer.Children.Add(btnSave);

        var btnLogs = CreateButton("查看拦截日志", isPrimary: false);
        btnLogs.Click += (_, _) =>
        {
            if (File.Exists(StateStore.LogPath)) Process.Start("notepad.exe", $"\"{StateStore.LogPath}\"");
            else MessageBox.Show("当前暂无拦截记录。", "拦截日志", MessageBoxButton.OK, MessageBoxImage.Information);
        };
        footer.Children.Add(btnLogs);
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);

        Content = root;
    }

    private void LoadAll()
    {
        var settings = StateStore.LoadAgentSettings();
        _txtCloudUrl.Text = string.IsNullOrWhiteSpace(settings.CloudServerUrl) ? "https://sprout.ciyuanllm.net" : settings.CloudServerUrl;
        _txtCloudToken.Password = settings.CloudApiToken;

        var policy = StateStore.LoadPolicy();
        _chkEnabled.IsChecked = policy.Enabled;
        var targetSet = new HashSet<string>(policy.TargetUsers, StringComparer.OrdinalIgnoreCase);

        _accounts.Clear();
        foreach (var u in WindowsAccountManager.GetInteractiveLocalUsers())
        {
            _accounts.Add(new AccountRowVm
            {
                Sid = u.Sid,
                Name = u.Name,
                FullName = u.FullName,
                IsAdmin = u.IsAdmin,
                Selected = targetSet.Count > 0 ? targetSet.Contains(u.Sid) : !u.IsAdmin
            });
        }

        _rules.Clear();
        foreach (var r in policy.Rules)
        {
            _rules.Add(new RuleRowVm
            {
                Enabled = r.Enabled,
                AppName = r.AppName,
                ProcessName = r.ProcessName,
                WeekdaySchedule = r.WeekdaySchedule,
                WeekendSchedule = r.WeekendSchedule,
                DailyLimitMinutes = r.DailyLimitMinutes
            });
        }

        _txtServiceStatus.Text = $"后台守护状态：{ServiceInstaller.GetServiceStatusSummary()} ｜ 本机应急网页：http://localhost:{settings.LocalWebPort}";
    }

    private void OnToggleAccountRole(object sender, RoutedEventArgs e)
    {
        var sel = _lstAccounts.SelectedItem as AccountRowVm ?? _accounts.FirstOrDefault(a => a.Selected);
        if (sel is null)
        {
            MessageBox.Show("请先点击选中一个需要切换权限的账户。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var res = WindowsAccountManager.SetAccountStandardOrAdmin(sel.Sid, makeStandardUser: sel.IsAdmin);
        MessageBox.Show(res.Message, res.Success ? "操作成功" : "提示", MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        if (res.Success) LoadAll();
    }

    private void OnScanAddApps(object sender, RoutedEventArgs e)
    {
        int added = 0;
        foreach (var app in AppDiscovery.ScanInstalledApps())
        {
            if (_rules.Any(r => string.Equals(r.ProcessName, app.Exe, StringComparison.OrdinalIgnoreCase))) continue;
            _rules.Add(new RuleRowVm
            {
                Enabled = false,
                AppName = app.Name,
                ProcessName = app.Exe,
                WeekdaySchedule = "18:00-20:30",
                WeekendSchedule = "09:00-11:30, 15:00-20:30",
                DailyLimitMinutes = 0
            });
            added++;
        }
        MessageBox.Show($"已扫描并补充 {added} 款本机应用到列表中，勾选「启用限制」后点击右下角保存即可生效。", "扫描完成");
    }

    private void OnBrowseExe(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "可执行程序 (*.exe)|*.exe",
            Multiselect = true,
            Title = "选择要守护使用时段的应用 (.exe)"
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames)
        {
            string exe = Path.GetFileName(f).ToLowerInvariant();
            if (_rules.Any(r => string.Equals(r.ProcessName, exe, StringComparison.OrdinalIgnoreCase))) continue;
            string name = Path.GetFileNameWithoutExtension(f);
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(f);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription)) name = vi.FileDescription;
            }
            catch { }
            _rules.Add(new RuleRowVm { Enabled = true, AppName = name, ProcessName = exe, WeekdaySchedule = "18:00-20:30", WeekendSchedule = "09:00-20:30" });
        }
    }

    private void OnSaveAndApply(object sender, RoutedEventArgs e)
    {
        _gridRules.CommitEdit(DataGridEditingUnit.Cell, true);
        _gridRules.CommitEdit(DataGridEditingUnit.Row, true);

        foreach (var r in _rules)
        {
            if (!ScheduleEvaluator.IsValidScheduleFormat(r.WeekdaySchedule) || !ScheduleEvaluator.IsValidScheduleFormat(r.WeekendSchedule))
            {
                MessageBox.Show($"应用「{r.AppName}」时段格式不正确，请使用如 18:00-20:30 或 禁止 / 全天。", "格式校验", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        var existing = StateStore.LoadPolicy();
        var updatedPolicy = new PolicyConfig
        {
            Version = existing.Version + 1,
            UpdatedAt = DateTimeOffset.UtcNow.ToString("O"),
            Enabled = _chkEnabled.IsChecked == true,
            TargetUsers = _accounts.Where(a => a.Selected).Select(a => a.Sid).ToList(),
            Rules = _rules.Select(r => new AppRule
            {
                AppName = r.AppName.Trim(),
                ProcessName = r.ProcessName.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? r.ProcessName.Trim() : r.ProcessName.Trim() + ".exe",
                Enabled = r.Enabled,
                WeekdaySchedule = r.WeekdaySchedule.Trim(),
                WeekendSchedule = r.WeekendSchedule.Trim(),
                DailyLimitMinutes = r.DailyLimitMinutes
            }).ToList()
        };

        StateStore.EnsureDirectories();
        StateStore.SavePolicy(updatedPolicy);
        ServiceInstaller.InstallAndStartService(
            serverUrl: _txtCloudUrl.Text,
            apiToken: _txtCloudToken.Password,
            webPin: string.IsNullOrWhiteSpace(_txtLocalPin.Password) ? null : _txtLocalPin.Password);
        _txtLocalPin.Clear();
        LoadAll();
        MessageBox.Show("配置已保存，跨账户后台守护服务已启动并实时生效！", "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static Border CreateCard() => new()
    {
        Background = Brushes.White,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 10, 14, 10),
        Margin = new Thickness(0, 0, 0, 10),
        BorderBrush = new SolidColorBrush(Color.FromRgb(225, 230, 235)),
        BorderThickness = new Thickness(1)
    };

    private static Button CreateButton(string text, bool isPrimary) => new()
    {
        Content = text,
        Padding = new Thickness(12, 6, 12, 6),
        Background = isPrimary ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : new SolidColorBrush(Color.FromRgb(243, 244, 246)),
        Foreground = isPrimary ? Brushes.White : Brushes.Black,
        BorderThickness = new Thickness(1),
        BorderBrush = isPrimary ? new SolidColorBrush(Color.FromRgb(29, 78, 216)) : new SolidColorBrush(Color.FromRgb(209, 213, 219))
    };
}
