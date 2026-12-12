using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

public static class AccessGuard
{
    public const int SessionIdleTimeoutMinutes = 30;
    private static DateTimeOffset _lastActivityUtc = DateTimeOffset.UtcNow;

    public static UserAccount? ActiveUser { get; private set; }
    public static string ActiveUserLabel => ActiveUser is null ? "本地默认" : $"{ActiveUser.DisplayName} ({UserAccountService.RoleLabel(ActiveUser.Role)})";

    public static void TouchSession() => _lastActivityUtc = DateTimeOffset.UtcNow;

    private static bool ExpireSessionIfIdle(string? dataDir = null)
    {
        if (ActiveUser is null) return false;
        if (DateTimeOffset.UtcNow - _lastActivityUtc <= TimeSpan.FromMinutes(SessionIdleTimeoutMinutes))
            return false;
        var prev = ActiveUser;
        ActiveUser = null;
        if (!string.IsNullOrWhiteSpace(dataDir))
            AuditLogStore.Append(dataDir, prev.Username, prev.Role.ToString(), "会话超时自动注销", $"空闲超过 {SessionIdleTimeoutMinutes} 分钟");
        return true;
    }

    public static void SetActiveUser(UserAccount? user, string? dataDir = null)
    {
        ActiveUser = user;
        _lastActivityUtc = DateTimeOffset.UtcNow;
        if (dataDir is not null)
            AuditLogStore.Append(dataDir, user?.Username ?? "本地默认", user?.Role.ToString() ?? "Default", user is null ? "退出登录" : "账号登录", ActiveUserLabel);
    }

    public static void Log(string dataDir, string action, string detail) =>
        AuditLogStore.Append(dataDir, ActiveUser?.Username ?? "本地默认", ActiveUser?.Role.ToString() ?? "Default", action, detail);

    public static bool IsCurrentUserAuthorized(LocalSettings settings, UserRole minRole)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.MultiUserEnabled || !settings.Users.Any(u => u.Enabled))
            return !settings.AccessProtection.Enabled;
        if (ExpireSessionIfIdle(settings.DataDirectory) || ActiveUser is null) return false;
        var currentRec = settings.Users.FirstOrDefault(u => u.Enabled && string.Equals(u.Username, ActiveUser.Username, StringComparison.OrdinalIgnoreCase));
        if (currentRec is null)
        {
            ActiveUser = null;
            return false;
        }
        ActiveUser = currentRec;
        TouchSession();
        return currentRec.Role >= minRole;
    }

    public static bool EnsureSettingsAccess(Window owner, string? settingsPath = null) =>
        EnsureRoleAccess(owner, UserRole.Engineer, settingsPath);

    public static bool EnsureAdminAccess(Window owner, string? settingsPath = null) =>
        EnsureRoleAccess(owner, UserRole.Admin, settingsPath);

    public static bool EnsureRoleAccess(Window owner, UserRole minRole, string? settingsPath = null)
    {
        try
        {
            var settings = LocalSettingsStore.Load(settingsPath);
            if (settings.MultiUserEnabled && settings.Users.Any(u => u.Enabled))
            {
                ExpireSessionIfIdle(settings.DataDirectory);
                if (ActiveUser is not null)
                {
                    var currentRec = settings.Users.FirstOrDefault(u => u.Enabled && string.Equals(u.Username, ActiveUser.Username, StringComparison.OrdinalIgnoreCase));
                    if (currentRec is null)
                    {
                        ActiveUser = null;
                    }
                    else if (currentRec.Role >= minRole)
                    {
                        ActiveUser = currentRec;
                        TouchSession();
                        return true;
                    }
                }
                var login = new UserLoginWindow(settings, minRole) { Owner = owner };
                if (login.ShowDialog() == true && login.AuthenticatedUser is not null)
                {
                    SetActiveUser(login.AuthenticatedUser, settings.DataDirectory);
                    return true;
                }
                return false;
            }
            if (!settings.AccessProtection.Enabled) return true;
            return new PasswordEntryWindow(settings.AccessProtection) { Owner = owner }.ShowDialog() == true;
        }
        catch (Exception ex) { MessageBox.Show(owner, "无法验证本机操作保护，未打开编辑功能。\n" + ex.Message, "操作保护", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
    }

    private sealed class PasswordEntryWindow : Window
    {
        private readonly PasswordBox _password = new() { Margin = new Thickness(0, 6, 0, 6) };
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, FontSize = 11 };
        public PasswordEntryWindow(AccessProtectionSettings protection)
        {
            Title = "安全性验证"; Width = 410; Height = 230; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var outer = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(227, 230, 234)) }; Content = outer;
            var bar = new Border { Background = new SolidColorBrush(Color.FromRgb(42, 46, 53)), Padding = new Thickness(12, 7, 12, 7), Child = new TextBlock { Text = "操作保护 — 请输入密码", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 13 } };
            DockPanel.SetDock(bar, Dock.Top); outer.Children.Add(bar);
            var p = new StackPanel { Margin = new Thickness(16, 12, 16, 12) }; outer.Children.Add(p);
            p.Children.Add(new TextBlock { Text = "进入测量设定、整合编辑或选项设定前需要验证密码：", FontSize = 11.5 });
            p.Children.Add(_password); p.Children.Add(_status);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) }; p.Children.Add(buttons);
            buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 4, 14, 4) });
            var confirm = new Button { Content = "确定", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 4, 16, 4) }; buttons.Children.Add(confirm);
            confirm.Click += (_, _) => { try { var password = _password.Password; _password.Clear(); if (PasswordProtection.Verify(protection, password)) DialogResult = true; else _status.Text = "密码不正确，未打开编辑功能。"; } catch (Exception ex) { _status.Text = "无法验证：" + ex.Message; } };
            Loaded += (_, _) => _password.Focus();
        }
    }

    public sealed class UserLoginWindow : Window
    {
        private readonly TextBox _user = new() { Height = 26, Margin = new Thickness(0, 3, 0, 8) };
        private readonly PasswordBox _pwd = new() { Height = 26, Margin = new Thickness(0, 3, 0, 6) };
        private readonly TextBlock _err = new() { Foreground = Brushes.Firebrick, FontSize = 11, TextWrapping = TextWrapping.Wrap };
        public UserAccount? AuthenticatedUser { get; private set; }

        public UserLoginWindow(LocalSettings settings, UserRole minRole)
        {
            Title = "账号登录验证"; Width = 420; Height = 275; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var outer = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(227, 230, 234)) }; Content = outer;
            var bar = new Border { Background = new SolidColorBrush(Color.FromRgb(42, 46, 53)), Padding = new Thickness(12, 8, 12, 8), Child = new TextBlock { Text = $"用户登录（需要 {UserAccountService.RoleLabel(minRole)} 或更高权限）", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 12.5 } };
            DockPanel.SetDock(bar, Dock.Top); outer.Children.Add(bar);
            var p = new StackPanel { Margin = new Thickness(16, 10, 16, 10) }; outer.Children.Add(p);
            p.Children.Add(new TextBlock { Text = "账号名：", FontSize = 11 }); p.Children.Add(_user);
            p.Children.Add(new TextBlock { Text = "密码：", FontSize = 11 }); p.Children.Add(_pwd);
            p.Children.Add(_err);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            btns.Children.Add(new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 4, 14, 4) });
            var ok = new Button { Content = "登录", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 4, 16, 4) };
            ok.Click += (_, _) =>
            {
                var found = UserAccountService.Authenticate(settings, _user.Text, _pwd.Password);
                _pwd.Clear();
                if (found is null) { _err.Text = "账号或密码错误，或账号已停用。"; return; }
                if (found.Role < minRole) { _err.Text = $"账号「{found.DisplayName}」权限为 {UserAccountService.RoleLabel(found.Role)}，不足以执行该操作。"; return; }
                AuthenticatedUser = found; DialogResult = true;
            };
            btns.Children.Add(ok); p.Children.Add(btns);
            Loaded += (_, _) => _user.Focus();
        }
    }
}

/// <summary>3-Tab Security Center: Single-Password Protection, Multi-Role User Accounts (RBAC), and Append-Only Audit Log.</summary>
public sealed class AccessProtectionWindow : Window
{
    private readonly string? _settingsPath;
    private readonly TabControl _tabs = new() { Margin = new Thickness(10, 8, 10, 8) };
    // Tab 1: Single password
    private readonly CheckBox _enabled = new() { Content = "启用本机单密码操作保护（编辑设定及选项需密码验证）", Margin = new Thickness(0, 4, 0, 8), FontWeight = FontWeights.SemiBold };
    private readonly PasswordBox _old = new() { Margin = new Thickness(0, 3, 0, 8) };
    private readonly PasswordBox _password = new() { Margin = new Thickness(0, 3, 0, 8) };
    private readonly PasswordBox _repeat = new() { Margin = new Thickness(0, 3, 0, 8) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Hex("#525C68"), FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _oldPanel = new();
    // Tab 2: Multi-role accounts
    private readonly CheckBox _multiUserBox = new() { Content = "启用多角色账号权限控制（操作员仅连续测量；工艺员可编辑设定；管理员可管理账号）", FontWeight = FontWeights.SemiBold, FontSize = 11.5 };
    private readonly ObservableCollection<UserRow> _userRows = [];
    private readonly DataGrid _userGrid = new() { IsReadOnly = false, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, RowHeaderWidth = 0, RowHeight = 25, Height = 155 };
    private readonly TextBox _newUserBox = new() { Width = 100, Height = 25 };
    private readonly TextBox _newDispBox = new() { Width = 100, Height = 25 };
    private readonly ComboBox _newRoleBox = new() { Width = 138, Height = 25, DisplayMemberPath = "Label", SelectedValuePath = "Role" };
    private readonly PasswordBox _newPwdBox = new() { Width = 115, Height = 25 };
    private readonly TextBlock _activeUserText = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1D5696") };
    // Tab 3: Audit log
    private readonly DataGrid _auditGrid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, RowHeaderWidth = 0, RowHeight = 24 };
    private readonly TextBlock _auditIntegrityText = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _auditIntegrityBanner = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 6) };
    private LocalSettings _workingSettings;

    public bool ProtectionEnabled { get; private set; }
    private sealed record RoleChoice(UserRole Role, string Label);
    private sealed class UserRow
    {
        public UserAccount Account { get; init; } = null!;
        public string Username => Account.Username;
        public string DisplayName => Account.DisplayName;
        public string RoleText => UserAccountService.RoleLabel(Account.Role);
        public bool Enabled { get => Account.Enabled; set => Account.Enabled = value; }
    }
    private sealed record AuditRow(string Seq, string Time, string User, string Role, string Action, string Detail, string HashShort);
    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public AccessProtectionWindow(string? settingsPath = null)
    {
        _settingsPath = settingsPath;
        _workingSettings = LocalSettingsStore.Load(settingsPath);
        ProtectionEnabled = _workingSettings.AccessProtection.Enabled;
        Title = "安全性设定与审计日志"; Width = 760; Height = 580; MinWidth = 680; MinHeight = 510; WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 8, 14, 8),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border { Width = 4, Height = 15, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) },
                    new TextBlock { Text = "安全性设定 — 密码保护 / 多角色账号 / 操作审计日志", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
                }
            }
        };
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var fDock = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5) });
        var save = new Button { Content = "保存安全策略", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(18, 5, 18, 5) };
        save.Click += Save; buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Dock.Right); fDock.Children.Add(buttons);
        fDock.Children.Add(_status);
        footer.Child = fDock; DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        outer.Children.Add(_tabs);
        _tabs.Items.Add(BuildSinglePwdTab());
        _tabs.Items.Add(BuildUsersTab());
        _tabs.Items.Add(BuildAuditTab());

        _enabled.IsChecked = ProtectionEnabled; _enabled.Checked += (_, _) => UpdateFields(); _enabled.Unchecked += (_, _) => UpdateFields(); UpdateFields();
        _status.Text = _workingSettings.MultiUserEnabled
            ? "多角色权限已启用：保存安全策略或增删账号需管理员 (Admin) 身份验证。"
            : ProtectionEnabled ? "单密码保护：已启用。" : "单密码保护：未启用（可选择单密码或多角色账号模式）。";
    }

    private TabItem BuildSinglePwdTab()
    {
        var body = new StackPanel { Margin = new Thickness(10) };
        var scopeGroup = new GroupBox { Header = "保护开关与适用范围", Margin = new Thickness(0, 0, 0, 8) };
        var scopeStack = new StackPanel();
        scopeStack.Children.Add(_enabled);
        scopeStack.Children.Add(new TextBlock { Text = "连续测量、统计分析与测量记录浏览不受限制。本功能为应用级防误操作保护，不替代操作系统账户权限。", TextWrapping = TextWrapping.Wrap, FontSize = 10.5, Foreground = Hex("#5B6573") });
        scopeGroup.Content = scopeStack; body.Children.Add(scopeGroup);

        var pwdGroup = new GroupBox { Header = "单密码设置（PBKDF2-SHA256 哈希存储，无明文）", Margin = new Thickness(0) };
        var pwdStack = new StackPanel();
        _oldPanel.Children.Add(new TextBlock { Text = "原密码（更改或关闭保护时必须验证）", FontSize = 11 }); _oldPanel.Children.Add(_old); pwdStack.Children.Add(_oldPanel);
        _oldPanel.Visibility = ProtectionEnabled ? Visibility.Visible : Visibility.Collapsed;
        pwdStack.Children.Add(new TextBlock { Text = "新密码（8～128 字符；保留当前密码时留空）", FontSize = 11 }); pwdStack.Children.Add(_password);
        pwdStack.Children.Add(new TextBlock { Text = "再次输入新密码", FontSize = 11 }); pwdStack.Children.Add(_repeat);
        pwdGroup.Content = pwdStack; body.Children.Add(pwdGroup);
        return new TabItem { Header = "单密码保护", Content = body };
    }

    private TabItem BuildUsersTab()
    {
        var body = new StackPanel { Margin = new Thickness(10) };
        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var switchBtn = new Button { Content = "切换 / 登录账号…", Padding = new Thickness(10, 4, 10, 4), FontSize = 11 };
        switchBtn.Click += (_, _) =>
        {
            if (!_workingSettings.Users.Any(u => u.Enabled)) { _status.Text = "请先添加至少一个账号。"; return; }
            var dlg = new AccessGuard.UserLoginWindow(_workingSettings, UserRole.Operator) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.AuthenticatedUser is not null)
            {
                AccessGuard.SetActiveUser(dlg.AuthenticatedUser, _workingSettings.DataDirectory);
                _activeUserText.Text = "当前登录：" + AccessGuard.ActiveUserLabel;
                LoadAuditRows();
            }
        };
        var logoutBtn = new Button { Content = "退出账号", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(5, 0, 0, 0), FontSize = 11 };
        logoutBtn.Click += (_, _) => { AccessGuard.SetActiveUser(null, _workingSettings.DataDirectory); _activeUserText.Text = "当前登录：" + AccessGuard.ActiveUserLabel; LoadAuditRows(); };
        DockPanel.SetDock(logoutBtn, Dock.Right); topRow.Children.Add(logoutBtn);
        DockPanel.SetDock(switchBtn, Dock.Right); topRow.Children.Add(switchBtn);
        _activeUserText.Text = "当前登录：" + AccessGuard.ActiveUserLabel;
        _activeUserText.VerticalAlignment = VerticalAlignment.Center;
        topRow.Children.Add(_activeUserText);
        body.Children.Add(topRow);

        _multiUserBox.IsChecked = _workingSettings.MultiUserEnabled;
        _multiUserBox.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(_multiUserBox);

        var addGrp = new GroupBox { Header = "新增账号（PBKDF2-SHA256 加密存储）", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(6, 5, 6, 6) };
        var addRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        _newRoleBox.ItemsSource = new[]
        {
            new RoleChoice(UserRole.Operator, "操作员 (Operator)"),
            new RoleChoice(UserRole.Engineer, "工艺员 (Engineer)"),
            new RoleChoice(UserRole.Admin, "管理员 (Admin)")
        };
        _newRoleBox.SelectedIndex = 2;
        AddMini(addRow, "账号名", _newUserBox);
        AddMini(addRow, "姓名", _newDispBox);
        AddMini(addRow, "角色", _newRoleBox);
        AddMini(addRow, "密码(≥6位)", _newPwdBox);
        var addUserBtn = new Button { Content = "+ 添加账号", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 0, 0) };
        addUserBtn.Click += (_, _) =>
        {
            try
            {
                AddAccountInternal(_newUserBox.Text, _newDispBox.Text, _newRoleBox.SelectedValue is UserRole r ? r : UserRole.Operator, _newPwdBox.Password);
                _newUserBox.Clear(); _newDispBox.Clear(); _newPwdBox.Clear();
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        addRow.Children.Add(addUserBtn);
        addGrp.Content = addRow;
        body.Children.Add(addGrp);

        _userGrid.Columns.Add(new DataGridCheckBoxColumn { Header = "启用", Binding = new Binding("Enabled") { Mode = BindingMode.TwoWay }, Width = 52 });
        _userGrid.Columns.Add(new DataGridTextColumn { Header = "账号名", Binding = new Binding("Username"), IsReadOnly = true, Width = 120 });
        _userGrid.Columns.Add(new DataGridTextColumn { Header = "显示姓名", Binding = new Binding("DisplayName"), IsReadOnly = true, Width = 140 });
        _userGrid.Columns.Add(new DataGridTextColumn { Header = "权限角色", Binding = new Binding("RoleText"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _userGrid.ItemsSource = _userRows;
        body.Children.Add(_userGrid);

        var delBtn = new Button { Content = "删除选中账号", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 6, 0, 0) };
        delBtn.Click += (_, _) => { if (_userGrid.SelectedItem is UserRow row) { _workingSettings.Users.Remove(row.Account); RefreshUsers(); } };
        body.Children.Add(delBtn);

        RefreshUsers();
        return new TabItem { Header = "多角色账号权限", Content = body };
    }

    private TabItem BuildAuditTab()
    {
        var dock = new DockPanel { Margin = new Thickness(10) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var refresh = new Button { Content = "刷新日志", Padding = new Thickness(10, 4, 10, 4) };
        refresh.Click += (_, _) => LoadAuditRows();
        var verify = new Button { Content = "校验日志完整性", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0) };
        verify.Click += (_, _) =>
        {
            var res = RefreshAuditIntegrity();
            _status.Text = res.Message;
        };
        var export = new Button { Content = "导出审计日志 CSV…", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0) };
        export.Click += (_, _) =>
        {
            var d = new SaveFileDialog { Title = "导出操作审计日志", Filter = "CSV 文件|*.csv", FileName = "audit-log.csv" };
            if (d.ShowDialog(this) != true) return;
            try
            {
                AuditLogStore.ExportCsv(AuditLogStore.ReadAll(_workingSettings.DataDirectory, int.MaxValue), d.FileName);
                _status.Text = "审计日志已导出：" + d.FileName;
            }
            catch (Exception ex) { _status.Text = "审计日志导出失败：" + ex.Message; }
        };
        bar.Children.Add(refresh); bar.Children.Add(verify); bar.Children.Add(export);
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);

        _auditIntegrityBanner.Child = _auditIntegrityText;
        DockPanel.SetDock(_auditIntegrityBanner, Dock.Top); dock.Children.Add(_auditIntegrityBanner);

        _auditGrid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new Binding("Seq"), Width = 44 });
        _auditGrid.Columns.Add(new DataGridTextColumn { Header = "时间", Binding = new Binding("Time"), Width = 136 });
        _auditGrid.Columns.Add(new DataGridTextColumn { Header = "账号", Binding = new Binding("User"), Width = 80 });
        _auditGrid.Columns.Add(new DataGridTextColumn { Header = "角色", Binding = new Binding("Role"), Width = 72 });
        _auditGrid.Columns.Add(new DataGridTextColumn { Header = "操作", Binding = new Binding("Action"), Width = 96 });
        _auditGrid.Columns.Add(new DataGridTextColumn { Header = "详情", Binding = new Binding("Detail"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _auditGrid.Columns.Add(new DataGridTextColumn { Header = "链式签章", Binding = new Binding("HashShort"), Width = 96 });
        dock.Children.Add(_auditGrid);
        LoadAuditRows();
        return new TabItem { Header = "操作审计日志", Content = dock };
    }

    private AuditLogVerificationResult RefreshAuditIntegrity()
    {
        var res = AuditLogStore.VerifyIntegrity(_workingSettings.DataDirectory);
        var writeWarn = string.IsNullOrWhiteSpace(AuditLogStore.LastWriteError) ? "" : $" ｜ ⚠ 最近写入异常：{AuditLogStore.LastWriteError}";
        if (res.IsValid && string.IsNullOrWhiteSpace(writeWarn))
        {
            _auditIntegrityBanner.Background = Hex("#E7F4EE");
            _auditIntegrityBanner.BorderBrush = Hex("#86C5A7");
            _auditIntegrityText.Foreground = Hex("#14644F");
            _auditIntegrityText.Text = "✓ " + res.Message;
        }
        else
        {
            _auditIntegrityBanner.Background = Hex("#FFF0F0");
            _auditIntegrityBanner.BorderBrush = Hex("#E5989B");
            _auditIntegrityText.Foreground = Hex("#A61E2A");
            _auditIntegrityText.Text = "⚠ " + res.Message + writeWarn;
        }
        return res;
    }

    private static void AddMini(WrapPanel p, string label, Control c)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 6, 2) };
        s.Children.Add(new TextBlock { Text = label, FontSize = 10, Foreground = Hex("#4B5563") });
        s.Children.Add(c);
        p.Children.Add(s);
    }

    private void RefreshUsers()
    {
        _userRows.Clear();
        foreach (var u in _workingSettings.Users) _userRows.Add(new UserRow { Account = u });
    }

    private void LoadAuditRows()
    {
        var entries = AuditLogStore.ReadAll(_workingSettings.DataDirectory);
        _auditGrid.ItemsSource = entries.Select(e => new AuditRow(
            e.Seq > 0 ? $"#{e.Seq}" : "旧",
            e.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            e.User, e.Role, e.Action, e.Detail,
            string.IsNullOrWhiteSpace(e.EntryHash) ? "未加签" : (e.EntryHash.Length >= 12 ? e.EntryHash[..12] : e.EntryHash))).ToList();
        RefreshAuditIntegrity();
    }

    internal void AddAccountInternal(string username, string displayName, UserRole role, string password)
    {
        if (_workingSettings.Users.Any(u => string.Equals(u.Username, username.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"账号「{username}」已存在。");
        var acc = UserAccountService.CreateAccount(username, displayName, role, password);
        _workingSettings.Users.Add(acc);
        RefreshUsers();
        _status.Text = $"已添加账号「{acc.Username}」({UserAccountService.RoleLabel(acc.Role)})，点击右下角「保存安全策略」生效。";
    }

    internal void SelectTabForVerification(int index) { if (index >= 0 && index < _tabs.Items.Count) _tabs.SelectedIndex = index; }
    internal void SetMultiUserCheckedForVerification(bool enabled) => _multiUserBox.IsChecked = enabled;
    internal bool TrySaveWithoutPromptForVerification() => SaveCore(allowInteractivePrompt: false);

    private void UpdateFields() { _password.IsEnabled = _repeat.IsEnabled = _enabled.IsChecked == true; }
    private void Save(object sender, RoutedEventArgs e)
    {
        if (SaveCore(allowInteractivePrompt: true))
            DialogResult = true;
    }

    private bool SaveCore(bool allowInteractivePrompt)
    {
        try
        {
            var settings = LocalSettingsStore.Load(_settingsPath);
            var adminAuthorized = false;
            if (settings.MultiUserEnabled && settings.Users.Any(u => u.Enabled && u.Role == UserRole.Admin))
            {
                adminAuthorized = allowInteractivePrompt
                    ? AccessGuard.EnsureAdminAccess(this, _settingsPath)
                    : AccessGuard.IsCurrentUserAuthorized(settings, UserRole.Admin);
                if (!adminAuthorized)
                    throw new UnauthorizedAccessException("多角色模式已启用，修改安全策略或账号需管理员 (Admin) 身份验证。");
                _activeUserText.Text = "当前登录：" + AccessGuard.ActiveUserLabel;
            }

            var current = _old.Password; var next = _password.Password; var repeat = _repeat.Password;
            if (settings.AccessProtection.Enabled) _oldPanel.Visibility = Visibility.Visible;
            var singlePwdUnchangedByAdmin = adminAuthorized &&
                (_enabled.IsChecked == true) == settings.AccessProtection.Enabled &&
                next.Length == 0 && repeat.Length == 0 && current.Length == 0;
            if (!singlePwdUnchangedByAdmin)
            {
                if (_enabled.IsChecked == true)
                {
                    if (next.Length == 0 && settings.AccessProtection.Enabled) { if (!PasswordProtection.Verify(settings.AccessProtection, current)) throw new UnauthorizedAccessException("原密码不正确，未保存。"); }
                    else { if (next != repeat) throw new ArgumentException("两次输入的新密码不一致。"); PasswordProtection.SetPassword(settings, current, next); }
                }
                else if (settings.AccessProtection.Enabled) PasswordProtection.Disable(settings, current);
            }

            _userGrid.CommitEdit(DataGridEditingUnit.Row, true);
            settings.Users = _workingSettings.Users;
            settings.MultiUserEnabled = _multiUserBox.IsChecked == true;
            if (settings.MultiUserEnabled && !settings.Users.Any(u => u.Enabled && u.Role == UserRole.Admin))
                throw new InvalidOperationException("启用多角色账号控制前，必须至少保留一个已启用的管理员（Admin）账号。");

            LocalSettingsStore.Save(settings, _settingsPath);
            AuditLogStore.Append(settings.DataDirectory, AccessGuard.ActiveUser?.Username ?? "本地默认", AccessGuard.ActiveUser?.Role.ToString() ?? "Admin", "保存安全策略", $"单密码={settings.AccessProtection.Enabled}, 多角色={settings.MultiUserEnabled}, 账号数={settings.Users.Count}");
            ProtectionEnabled = settings.AccessProtection.Enabled; _old.Clear(); _password.Clear(); _repeat.Clear();
            return true;
        }
        catch (Exception ex)
        {
            _old.Clear(); _password.Clear(); _repeat.Clear();
            _status.Text = "保护设置未保存：" + ex.Message;
            return false;
        }
    }
}
