using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>instrument Multi-Template Model Recognition Plan Editor (.fmrec) backed by QiVision FindGenericShapeModel.</summary>
public sealed class ModelRecognitionWindow : Window
{
    private readonly TextBox _nameBox = new() { Text = "多模板自动型号识别", Height = 26 };
    private readonly CheckBox _multiBox = new() { Content = "多工件同框时逐件识别并测量", IsChecked = true, FontSize = 11.5 };
    private readonly CheckBox _skipIncompleteBox = new() { Content = "只跳过超出画面的不完整工件", IsChecked = true, FontSize = 11.5 };
    private readonly TextBox _maxWorkpiecesBox = new() { Text = "12", Height = 24, Width = 58 };
    private readonly TextBox _maxOverlapBox = new() { Text = "0.35", Height = 24, Width = 58 };
    private readonly ObservableCollection<RowItem> _rows = [];
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        SelectionMode = DataGridSelectionMode.Single,
        RowHeaderWidth = 0
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Hex("#4B5563") };
    private string _currentPath = "";

    public string SelectedPlanPath { get; private set; } = "";

    private sealed class RowItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public bool Enabled { get; set; } = true;
        public string Name { get; set; } = "";
        public string MinScoreText { get; set; } = "";
        public int ItemCount { get; set; }
        public string ProgramPath { get; set; } = "";
    }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public ModelRecognitionWindow(string? initialPlanPath = null)
    {
        Title = "多模板自动型号识别 (.fmrec)";
        Width = 860; Height = 600; MinWidth = 740; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"), BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 9, 14, 9)
        };
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "多模板自动型号识别方案", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        head.Children.Add(new TextBlock { Text = "加入多个已注册定位图样的测量程序（.fmprog）；连续测量时自动识别视野内各工件型号并调用对应程序逐件测量，只跳过超画面残件。", FontSize = 11, Foreground = Hex("#B6C0CC"), Margin = new Thickness(0, 2, 0, 0) });
        topBar.Child = head;
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DCE0E6"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var fDock = new DockPanel();
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        var saveOnly = new Button { Content = "保存方案…", Padding = new Thickness(12, 5, 12, 5) };
        saveOnly.Click += (_, _) => SaveInteractive(false);
        var saveAndUse = new Button { Content = "保存并用于连续测量", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(14, 5, 14, 5) };
        saveAndUse.Click += (_, _) => SaveInteractive(true);
        btns.Children.Add(cancel); btns.Children.Add(saveOnly); btns.Children.Add(saveAndUse);
        DockPanel.SetDock(btns, Dock.Right); fDock.Children.Add(btns);
        fDock.Children.Add(_status);
        footer.Child = fDock;
        DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        var body = new DockPanel { Margin = new Thickness(12, 10, 12, 8) };
        outer.Children.Add(body);

        // Top config bar
        var cfgBorder = new Border { Background = Hex("#F5F7FA"), BorderBrush = Hex("#BCC4CF"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
        var cfgStack = new StackPanel();
        var r1 = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        r1.Children.Add(new TextBlock { Text = "识别方案名称：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) });
        var openBtn = new Button { Content = "载入方案 (.fmrec)…", Padding = new Thickness(10, 3, 10, 3), FontSize = 11, Margin = new Thickness(8, 0, 0, 0) };
        openBtn.Click += (_, _) => OpenInteractive();
        DockPanel.SetDock(openBtn, Dock.Right); r1.Children.Add(openBtn);
        r1.Children.Add(_nameBox);
        cfgStack.Children.Add(r1);

        var r2 = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _multiBox.Margin = new Thickness(0, 0, 14, 0);
        _skipIncompleteBox.Margin = new Thickness(0, 0, 14, 0);
        r2.Children.Add(_multiBox);
        r2.Children.Add(_skipIncompleteBox);
        r2.Children.Add(new TextBlock { Text = "最多件数：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 });
        _maxWorkpiecesBox.Margin = new Thickness(3, 0, 10, 0);
        r2.Children.Add(_maxWorkpiecesBox);
        r2.Children.Add(new TextBlock { Text = "重叠率：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 });
        _maxOverlapBox.Margin = new Thickness(3, 0, 0, 0);
        r2.Children.Add(_maxOverlapBox);
        cfgStack.Children.Add(r2);
        cfgBorder.Child = cfgStack;
        DockPanel.SetDock(cfgBorder, Dock.Top); body.Children.Add(cfgBorder);

        // Toolbar for adding/removing model programs
        var toolRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var addBtn = new Button { Content = "+ 添加型号程序 (.fmprog)…", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(12, 4, 12, 4), FontSize = 11.5 };
        addBtn.Click += (_, _) => AddProgramInteractive();
        var removeBtn = new Button { Content = "移除选中", Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5 };
        removeBtn.Click += (_, _) => { if (_grid.SelectedItem is RowItem row) _rows.Remove(row); };
        toolRow.Children.Add(addBtn); toolRow.Children.Add(removeBtn);
        DockPanel.SetDock(toolRow, Dock.Top); body.Children.Add(toolRow);

        // Grid
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "启用", Binding = new System.Windows.Data.Binding("Enabled"), Width = 48 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "型号名称", Binding = new System.Windows.Data.Binding("Name"), Width = 190 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "相似度下限(留空随程序)", Binding = new System.Windows.Data.Binding("MinScoreText"), Width = 140 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "项目数", Binding = new System.Windows.Data.Binding("ItemCount"), Width = 62, IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "源程序路径", Binding = new System.Windows.Data.Binding("ProgramPath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.ItemsSource = _rows;
        body.Children.Add(_grid);
        _status.Text = "请添加至少 1 个已注册定位图样的 .fmprog 程序（最多 16 个型号）。";
        if (!string.IsNullOrWhiteSpace(initialPlanPath) && File.Exists(initialPlanPath))
            LoadPlanFromPath(initialPlanPath);
    }

    public void AddProgramForVerification(string programPath, string? displayName = null, double? minScoreOverride = null)
    {
        var p = ProgramStorage.Load(programPath);
        if (!p.Template.Enabled || !File.Exists(p.Template.ModelPath))
            throw new InvalidOperationException($"程序「{p.Name}」未注册有效定位图样，不能加入多模板识别。");
        _rows.Add(new RowItem
        {
            Name = string.IsNullOrWhiteSpace(displayName) ? p.Name : displayName,
            MinScoreText = minScoreOverride is double ms ? ms.ToString("0.##", CultureInfo.InvariantCulture) : "",
            ItemCount = p.Items.Count,
            ProgramPath = Path.GetFullPath(programPath),
            Enabled = true
        });
        _status.Text = $"已添加型号「{p.Name}」（当前共 {_rows.Count} 个型号）。";
    }

    public ModelRecognitionPlan BuildPlan()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (!int.TryParse(_maxWorkpiecesBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxW) || maxW < 1 || maxW > 32)
            throw new FormatException("最多检出件数须为 1～32。");
        if (!double.TryParse(_maxOverlapBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ov) || !double.IsFinite(ov) || ov < 0.0 || ov > 1.0)
            throw new FormatException("最大重叠率须为 0.00～1.00。");

        var plan = new ModelRecognitionPlan
        {
            Name = string.IsNullOrWhiteSpace(_nameBox.Text) ? "多模板自动型号识别" : _nameBox.Text.Trim(),
            MultiWorkpiece = _multiBox.IsChecked == true,
            MaxWorkpieces = maxW,
            MaxOverlap = ov,
            SkipOutOfBoundsWorkpieces = _skipIncompleteBox.IsChecked == true
        };
        foreach (var r in _rows)
        {
            double? scoreOvr = null;
            if (!string.IsNullOrWhiteSpace(r.MinScoreText))
            {
                if (!double.TryParse(r.MinScoreText, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) || !double.IsFinite(s) || s < 0.1 || s > 0.95)
                    throw new FormatException($"型号「{r.Name}」相似度下限须为 0.10～0.95 或留空。");
                scoreOvr = s;
            }
            plan.Entries.Add(new ModelRecognitionEntry
            {
                Id = r.Id,
                Name = r.Name.Trim(),
                ProgramPath = r.ProgramPath,
                Enabled = r.Enabled,
                MinScoreOverride = scoreOvr
            });
        }
        RecognitionStorage.Validate(plan);
        return plan;
    }

    public void SavePlanForVerification(string path)
    {
        var plan = BuildPlan();
        RecognitionStorage.Save(plan, path);
        _currentPath = path;
        SelectedPlanPath = path;
        _status.Text = "已保存多模板识别方案：" + path;
    }

    private void AddProgramInteractive()
    {
        var dataDir = LocalSettingsStore.Load().DataDirectory;
        var browser = new ProgramBrowserWindow(dataDir, false) { Owner = this };
        if (browser.ShowDialog() != true || string.IsNullOrWhiteSpace(browser.SelectedPath)) return;
        try { AddProgramForVerification(browser.SelectedPath); }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "无法添加型号程序", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void OpenInteractive()
    {
        var d = new OpenFileDialog { Title = "载入多模板识别方案", Filter = "多模板识别方案|*.fmrec", InitialDirectory = LocalSettingsStore.Load().DataDirectory };
        if (d.ShowDialog(this) != true) return;
        LoadPlanFromPath(d.FileName);
    }

    private void LoadPlanFromPath(string path)
    {
        try
        {
            var plan = RecognitionStorage.Load(path);
            _currentPath = plan.FilePath;
            _nameBox.Text = plan.Name;
            _multiBox.IsChecked = plan.MultiWorkpiece;
            _skipIncompleteBox.IsChecked = plan.SkipOutOfBoundsWorkpieces;
            _maxWorkpiecesBox.Text = plan.MaxWorkpieces.ToString(CultureInfo.InvariantCulture);
            _maxOverlapBox.Text = plan.MaxOverlap.ToString("0.##", CultureInfo.InvariantCulture);
            _rows.Clear();
            var brokenCount = 0;
            foreach (var e in plan.Entries)
            {
                var count = 0;
                if (File.Exists(e.ProgramPath))
                {
                    try { count = ProgramStorage.Load(e.ProgramPath).Items.Count; }
                    catch { brokenCount++; }
                }
                else
                {
                    brokenCount++;
                }
                _rows.Add(new RowItem
                {
                    Id = e.Id, Enabled = e.Enabled, Name = e.Name,
                    MinScoreText = e.MinScoreOverride is double ms ? ms.ToString("0.##", CultureInfo.InvariantCulture) : "",
                    ItemCount = count, ProgramPath = e.ProgramPath
                });
            }
            _status.Text = brokenCount > 0
                ? $"已载入方案：{plan.Name}（{_rows.Count} 个型号，其中 {brokenCount} 个源程序缺失或损坏，请检查路径）"
                : $"已载入方案：{plan.Name}（{_rows.Count} 个型号）";
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "载入失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void SaveInteractive(bool useImmediately)
    {
        try
        {
            var plan = BuildPlan();
            var dir = LocalSettingsStore.Load().DataDirectory;
            Directory.CreateDirectory(dir);
            var d = new SaveFileDialog
            {
                Title = "保存多模板型号识别方案",
                Filter = "多模板识别方案|*.fmrec",
                FileName = string.IsNullOrEmpty(_currentPath)
                    ? string.Concat((plan.Name ?? "多模板识别").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".fmrec"
                    : Path.GetFileName(_currentPath),
                InitialDirectory = string.IsNullOrEmpty(_currentPath) ? dir : Path.GetDirectoryName(_currentPath)
            };
            if (d.ShowDialog(this) != true) return;
            RecognitionStorage.Save(plan, d.FileName);
            _currentPath = d.FileName;
            SelectedPlanPath = d.FileName;
            _status.Text = "已保存多模板识别方案：" + d.FileName;
            if (useImmediately) DialogResult = true;
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
