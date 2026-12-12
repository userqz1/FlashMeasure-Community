using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Statistical analysis window: choose source program/range/lot/operator/machine, extract, inspect SPC charts &amp; multi-run profile statistics, and export.</summary>
public sealed class StatisticsWindow : Window
{
    private const string AllMachinesOption = "全部";

    private readonly string _directory;
    private readonly ComboBox _program = new() { MinWidth = 220, Margin = new Thickness(0, 2, 0, 2) };
    private readonly TextBlock _dateSearchHint = new() { FontSize = 10, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DatePicker _from = new() { Width = 110, Margin = new Thickness(0, 2, 6, 2) };
    private readonly DatePicker _to = new() { Width = 110, Margin = new Thickness(0, 2, 6, 2) };
    private readonly TextBox _last = new() { Width = 54, Text = "", Margin = new Thickness(0, 2, 6, 2) };
    private readonly ComboBox _lot = new() { Width = 96, IsEditable = true, Margin = new Thickness(0, 2, 6, 2) };
    private readonly ComboBox _operator = new() { Width = 84, IsEditable = true, Margin = new Thickness(0, 2, 6, 2) };
    private readonly ComboBox _machine = new() { Width = 94, Margin = new Thickness(0, 2, 6, 2) };
    private readonly TextBox _bins = new() { Width = 54, Text = "10", Margin = new Thickness(0, 2, 8, 2) };
    private readonly ListBox _items = new() { BorderThickness = new Thickness(0), DisplayMemberPath = "Name", Background = Brushes.White };
    private readonly TextBlock _source = new() { TextWrapping = TextWrapping.Wrap, Foreground = Hex("#525C68"), FontSize = 11 };
    private readonly TextBlock _summary = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Hex("#1F262E") };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Foreground = Hex("#576270"), FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
    private readonly DataGrid _statistics = Grid();
    private readonly DataGrid _data = Grid();
    private readonly DataGrid _allSummaryGrid = Grid();
    private readonly TabControl _tabs = new();
    private readonly StatisticsChart _trend = new(false);
    private readonly StatisticsChart _histogram = new(true);
    private readonly ComboBox _profileItemBox = new() { Width = 185, DisplayMemberPath = "Name", Margin = new Thickness(4, 0, 12, 0) };
    private readonly ComboBox _profileModeBox = new() { Width = 195, Margin = new Thickness(4, 0, 12, 0) };
    private readonly ProfileStatisticsCanvas _profileChart = new();
    private readonly Button _exportProfilePngBtn = new() { Content = "导出轮廓统计图 PNG…", Padding = new Thickness(10, 3, 10, 3), FontSize = 11, IsEnabled = false };
    private readonly CheckBox _trendAutoRange = new() { Content = "纵轴自动适配实测数据范围（默认含公差上下限）", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _excludeStatus = new() { FontSize = 11, Foreground = Hex("#525C68"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _extract = new() { Content = "执行抽取", Padding = new Thickness(14, 6, 14, 6) };
    private readonly Button _export = new() { Content = "CSV", IsEnabled = false, Padding = new Thickness(10, 5, 10, 5) };
    private readonly Button _exportXlsx = new() { Content = "Excel (.xlsx)", IsEnabled = false, Padding = new Thickness(10, 5, 10, 5) };
    private readonly Button _exportQdas = new() { Content = "Q-DAS (.dfq)", IsEnabled = false, Padding = new Thickness(10, 5, 10, 5) };
    private readonly Button _exportPng = new() { Content = "图表 PNG", IsEnabled = false, Padding = new Thickness(10, 5, 10, 5) };
    private readonly Button _exportReport = new() { Content = "检验报告 HTML", IsEnabled = false, Padding = new Thickness(10, 5, 10, 5) };
    private readonly TaskCompletionSource<bool> _initialLoad = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private StatisticsLoadResult _loaded = new([], 0, null);
    private IReadOnlyList<ProductionRecord> _selected = [];
    private readonly HashSet<string> _excludedPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool _syncingProfileUi;
    private bool _syncingMetadataChoices;
    private IReadOnlyList<ProductionRecord> ActiveRecords
    {
        get
        {
            if (_excludedPaths.Count == 0) return _selected;
            var list = new List<ProductionRecord>(_selected.Count);
            foreach (var r in _selected)
            {
                if (_excludedPaths.Contains(r.FilePath)) continue;
                if (r.Run.Workpieces is { Count: > 1 } wps)
                {
                    var keptWps = wps.Where(w => !_excludedPaths.Contains(ExclusionKey(r.FilePath, w.Index))).ToList();
                    if (keptWps.Count == 0) continue;
                    if (keptWps.Count < wps.Count)
                    {
                        var clonedRun = new RunResult
                        {
                            Timestamp = r.Run.Timestamp,
                            ProgramName = r.Run.ProgramName,
                            ImagePath = r.Run.ImagePath,
                            ImageWidth = r.Run.ImageWidth,
                            ImageHeight = r.Run.ImageHeight,
                            Unit = r.Run.Unit,
                            Located = r.Run.Located,
                            LocationScore = r.Run.LocationScore,
                            LocationX = r.Run.LocationX,
                            LocationY = r.Run.LocationY,
                            AngleDegrees = r.Run.AngleDegrees,
                            ElapsedMilliseconds = r.Run.ElapsedMilliseconds,
                            Verdict = keptWps.Any(w => w.Verdict == "未测出") ? "未测出" : keptWps.Any(w => w.Verdict == "NG") ? "NG" : "OK",
                            HasWarning = keptWps.All(w => w.Verdict == "OK") && keptWps.Any(w => w.HasWarning),
                            Message = r.Run.Message,
                            LotNumber = r.Run.LotNumber,
                            SerialNumber = r.Run.SerialNumber,
                            OperatorName = r.Run.OperatorName,
                            MachineId = r.Run.MachineId,
                            RecognizedModelName = r.Run.RecognizedModelName,
                            SkippedIncompleteWorkpieces = r.Run.SkippedIncompleteWorkpieces,
                            Items = keptWps[0].Items,
                            Workpieces = keptWps
                        };
                        list.Add(new ProductionRecord(r.FilePath, clonedRun, r.MachineId));
                        continue;
                    }
                }
                list.Add(r);
            }
            return list;
        }
    }

    private static string ExclusionKey(string filePath, int workpieceIndex) =>
        workpieceIndex > 0 ? $"{filePath}#wp{workpieceIndex}" : filePath;

    public Task InitialLoad => _initialLoad.Task;
    public int SourceRecordCount => _loaded.Records.Count;
    public StatisticsSeries? CurrentSeries { get; private set; }
    public IReadOnlyList<StatisticsSeries> AllItemSummaries { get; private set; } = [];
    public ProfileStatisticsResult? CurrentProfileStatistics { get; private set; }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public StatisticsWindow(string recordsDirectory)
    {
        _directory = Path.GetFullPath(recordsDirectory);
        Title = "统计 · 分析";
        AppTheme.ApplyWorkAreaBounds(this, 1280, 840, 1080, 680);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;

        // Top compact instrument title bar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 7, 14, 7)
        };
        var topDock = new DockPanel();
        var recordsShortcut = new Button { Content = "测量记录浏览…", Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        recordsShortcut.Click += (_, _) => new RecordsWindow(_directory) { Owner = this }.ShowDialog();
        DockPanel.SetDock(recordsShortcut, Dock.Right);
        topDock.Children.Add(recordsShortcut);
        var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLeft.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) });
        titleLeft.Children.Add(new TextBlock { Text = "统计 · 分析", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        titleLeft.Children.Add(new TextBlock { Text = "测量记录统计值 / 趋势图 / 直方图 / 轮廓统计（支持按日期搜索、机体编号、批号与担当者筛选）", FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(12, 1, 0, 0) });
        topDock.Children.Add(titleLeft);
        topBar.Child = topDock;
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var root = new System.Windows.Controls.Grid { Margin = new Thickness(10, 8, 10, 8) };
        outer.Children.Add(root);
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });

        // Top GroupBox Filter Strip: [提取对象] | [提取范围与附加信息筛选] | [执行]
        var filterRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 8) };
        filterRow.ColumnDefinitions.Add(new() { Width = new GridLength(285) });
        filterRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        filterRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        root.Children.Add(filterRow);

        var grpTarget = new GroupBox { Header = "提取对象", Margin = new Thickness(0, 0, 6, 0) };
        var targetPanel = new StackPanel();
        targetPanel.Children.Add(new TextBlock { Text = "测量设定文件名", FontSize = 10.5, Foreground = Hex("#545F6D") });
        targetPanel.Children.Add(_program);
        var dateSearchRow = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
        var dateSearchBtn = new Button { Content = "按日期搜索文件…", Padding = new Thickness(8, 2, 8, 2), FontSize = 10.5 };
        dateSearchBtn.Click += (_, _) => SearchProgramsByDate();
        DockPanel.SetDock(dateSearchBtn, Dock.Left);
        dateSearchRow.Children.Add(dateSearchBtn);
        dateSearchRow.Children.Add(_dateSearchHint);
        targetPanel.Children.Add(dateSearchRow);
        grpTarget.Content = targetPanel;
        filterRow.Children.Add(grpTarget);

        var grpRange = new GroupBox { Header = "提取范围与附加信息筛选", Margin = new Thickness(0, 0, 6, 0) };
        var rangePanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        Field(rangePanel, "开始日期", _from);
        Field(rangePanel, "结束日期", _to);
        Field(rangePanel, "过去件数", _last);
        Field(rangePanel, "批号（空=全部）", _lot);
        Field(rangePanel, "担当者（空=全部）", _operator);
        Field(rangePanel, "机体编号", _machine);
        var quickBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 0, 1) };
        var all = new Button { Content = "全部", Padding = new Thickness(8, 4, 8, 4), FontSize = 11 };
        all.Click += (_, _) =>
        {
            _from.SelectedDate = null;
            _to.SelectedDate = null;
            _last.Clear();
            _lot.Text = "";
            _operator.Text = "";
            if (_machine.Items.Count > 0) _machine.SelectedIndex = 0;
            RestoreAllPrograms();
        };
        quickBtns.Children.Add(all);
        var today = new Button { Content = "今天", Padding = new Thickness(8, 4, 8, 4), FontSize = 11 };
        today.Click += (_, _) => { _from.SelectedDate = _to.SelectedDate = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date; };
        quickBtns.Children.Add(today);
        rangePanel.Children.Add(quickBtns);
        grpRange.Content = rangePanel;
        System.Windows.Controls.Grid.SetColumn(grpRange, 1); filterRow.Children.Add(grpRange);

        var grpActions = new GroupBox { Header = "执行", Margin = new Thickness(0) };
        var actStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _extract.Style = (Style)Application.Current.FindResource("PrimaryButton");
        actStack.Children.Add(_extract);
        var refresh = new Button { Content = "重新读取", Padding = new Thickness(9, 6, 9, 6) }; refresh.Click += async (_, _) => await LoadSource();
        actStack.Children.Add(refresh);
        grpActions.Content = actStack;
        System.Windows.Controls.Grid.SetColumn(grpActions, 2); filterRow.Children.Add(grpActions);

        // Body: Left Item List | Right Tabs (统计值 / 趋势图 / 直方图 / 数据一览 / 全项目能力汇总 / 轮廓统计)
        var body = new System.Windows.Controls.Grid();
        body.ColumnDefinitions.Add(new() { Width = new GridLength(220) });
        body.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        System.Windows.Controls.Grid.SetRow(body, 1); root.Children.Add(body);

        var leftBorder = new Border { Background = Brushes.White, BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
        var left = new DockPanel(); leftBorder.Child = left;
        var leftHead = new Border { Background = Hex("#E5E9EE"), BorderBrush = Hex("#C2C9D2"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 5, 10, 5), Child = new TextBlock { Text = "测量项目", FontWeight = FontWeights.SemiBold, FontSize = 11.5 } };
        DockPanel.SetDock(leftHead, Dock.Top); left.Children.Add(leftHead); left.Children.Add(_items);
        body.Children.Add(leftBorder);

        var right = new DockPanel(); System.Windows.Controls.Grid.SetColumn(right, 1); body.Children.Add(right);
        var summaryBanner = new Border { Background = Hex("#F5F6F8"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6) };
        var summaryPanel = new StackPanel(); summaryPanel.Children.Add(_summary); summaryPanel.Children.Add(_note); summaryBanner.Child = summaryPanel;
        DockPanel.SetDock(summaryBanner, Dock.Top); right.Children.Add(summaryBanner);

        right.Children.Add(_tabs);
        _tabs.Items.Add(new TabItem { Header = "统计值", Content = _statistics });

        var trendPanel = new DockPanel();
        var trendCfg = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C6CDD6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 4, 8, 4), Child = _trendAutoRange };
        _trendAutoRange.Checked += (_, _) => { _trend.AutoFitDataRange = true; };
        _trendAutoRange.Unchecked += (_, _) => { _trend.AutoFitDataRange = false; };
        DockPanel.SetDock(trendCfg, Dock.Top); trendPanel.Children.Add(trendCfg); trendPanel.Children.Add(_trend);
        _tabs.Items.Add(new TabItem { Header = "趋势图", Content = trendPanel });

        var histPanel = new DockPanel();
        var histConfig = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C6CDD6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 4, 6, 4) };
        var histRow = new StackPanel { Orientation = Orientation.Horizontal };
        histRow.Children.Add(new TextBlock { Text = "分割数（1～100）：", Margin = new Thickness(4, 0, 4, 0), FontSize = 11 });
        histRow.Children.Add(_bins);
        var rebin = new Button { Content = "更新图表", Padding = new Thickness(10, 3, 10, 3), FontSize = 11 }; histRow.Children.Add(rebin);
        histConfig.Child = histRow; DockPanel.SetDock(histConfig, Dock.Top); histPanel.Children.Add(histConfig); histPanel.Children.Add(_histogram);
        _tabs.Items.Add(new TabItem { Header = "直方图", Content = histPanel });

        var dataPanel = new DockPanel();
        var dataBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C6CDD6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 4, 6, 4) };
        var dataRow = new StackPanel { Orientation = Orientation.Horizontal };
        var exclBtn = new Button { Content = "剔除选中异常点（临时重算）", Padding = new Thickness(9, 3, 9, 3), FontSize = 11 };
        exclBtn.Click += (_, _) => ExcludeSelectedPoint();
        var restoreBtn = new Button { Content = "恢复全部样本", Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(4, 0, 0, 0) };
        restoreBtn.Click += (_, _) => { _excludedPaths.Clear(); RefreshExcludedUi(); };
        dataRow.Children.Add(exclBtn); dataRow.Children.Add(restoreBtn); dataRow.Children.Add(_excludeStatus);
        dataBar.Child = dataRow; DockPanel.SetDock(dataBar, Dock.Top); dataPanel.Children.Add(dataBar); dataPanel.Children.Add(_data);
        _tabs.Items.Add(new TabItem { Header = "数据一览", Content = dataPanel });

        var allPanel = new DockPanel();
        var allBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C6CDD6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 4, 6, 4) };
        var allRow = new DockPanel();
        var exportAllBtn = new Button { Content = "导出全项能力汇总 CSV…", Padding = new Thickness(10, 3, 10, 3), FontSize = 11 };
        exportAllBtn.Click += (_, _) => ExportAllItemsSummaryCsv();
        DockPanel.SetDock(exportAllBtn, Dock.Right); allRow.Children.Add(exportAllBtn);
        allRow.Children.Add(new TextBlock { Text = "当前筛选范围内所有测量项目的横向 SPC 能力汇总（不修改原始记录）", FontSize = 11, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Center });
        allBar.Child = allRow; DockPanel.SetDock(allBar, Dock.Top); allPanel.Children.Add(allBar); allPanel.Children.Add(_allSummaryGrid);
        _tabs.Items.Add(new TabItem { Header = "全项目能力汇总", Content = allPanel });

        // 6th Tab: 轮廓统计 (Multi-run Contour / Deviation Envelope Statistics)
        var profilePanel = new DockPanel();
        var profileBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C6CDD6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 4, 6, 4) };
        var profileDock = new DockPanel { LastChildFill = false };
        var profLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        profLeft.Children.Add(new TextBlock { Text = "轮廓项目：", FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        profLeft.Children.Add(_profileItemBox);
        profLeft.Children.Add(new TextBlock { Text = "显示模式：", FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        _profileModeBox.ItemsSource = new[]
        {
            "1: 全部测量值的分布",
            "2: 公差内分布",
            "3: NG 处分布",
            "4: 偏离量分散",
            "5: 偏离量倾斜度"
        };
        _profileModeBox.SelectedIndex = 0;
        profLeft.Children.Add(_profileModeBox);
        DockPanel.SetDock(profLeft, Dock.Left);
        profileDock.Children.Add(profLeft);
        _exportProfilePngBtn.Click += ExportProfileChartClick;
        DockPanel.SetDock(_exportProfilePngBtn, Dock.Right);
        profileDock.Children.Add(_exportProfilePngBtn);
        profileBar.Child = profileDock;
        DockPanel.SetDock(profileBar, Dock.Top);
        profilePanel.Children.Add(profileBar);
        var profileCanvasFrame = new Border { Background = Hex("#0D1117"), ClipToBounds = true, Child = _profileChart };
        profilePanel.Children.Add(profileCanvasFrame);
        _tabs.Items.Add(new TabItem { Header = "轮廓统计", Content = profilePanel });

        Add(_statistics, "统计项目", "Name", 240); Add(_statistics, "结果", "Value", 1, true);
        Add(_data, "序号", "Sequence", 48); Add(_data, "时间", "TimeText", 136); Add(_data, "机体", "MachineId", 66); Add(_data, "批号", "LotNumber", 88); Add(_data, "串行", "SerialNumber", 62); Add(_data, "担当者", "OperatorName", 68);
        Add(_data, "测量值", "ValueText", 88); Add(_data, "单位", "Unit", 46); Add(_data, "判定", "Verdict", 64); Add(_data, "说明", "Message", 1, true);
        Add(_allSummaryGrid, "测量项目", "ItemName", 150); Add(_allSummaryGrid, "有效", "Valid", 48); Add(_allSummaryGrid, "OK/NG", "OkNg", 64); Add(_allSummaryGrid, "均值", "MeanText", 82); Add(_allSummaryGrid, "标准差 s", "StdText", 78); Add(_allSummaryGrid, "Cp", "CpText", 58); Add(_allSummaryGrid, "Cpk", "CpkText", 58); Add(_allSummaryGrid, "单位", "Unit", 44); Add(_allSummaryGrid, "能力说明", "Note", 1, true);

        var footer = new Border { Background = Hex("#EAECEF"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 5, 8, 5), Margin = new Thickness(0, 8, 0, 0) };
        var footerDock = new DockPanel();
        var closeBtn = new Button { Content = "关闭", Padding = new Thickness(14, 5, 14, 5), IsCancel = true };
        DockPanel.SetDock(closeBtn, Dock.Right); footerDock.Children.Add(closeBtn);
        DockPanel.SetDock(_export, Dock.Right); footerDock.Children.Add(_export);
        DockPanel.SetDock(_exportXlsx, Dock.Right); footerDock.Children.Add(_exportXlsx);
        DockPanel.SetDock(_exportQdas, Dock.Right); footerDock.Children.Add(_exportQdas);
        DockPanel.SetDock(_exportPng, Dock.Right); footerDock.Children.Add(_exportPng);
        DockPanel.SetDock(_exportReport, Dock.Right); footerDock.Children.Add(_exportReport);
        footerDock.Children.Add(_source);
        footer.Child = footerDock;
        System.Windows.Controls.Grid.SetRow(footer, 2); root.Children.Add(footer);

        _program.SelectionChanged += (_, _) => { RefreshMetadataChoices(); ResetExtraction(); };
        _from.SelectedDateChanged += (_, _) => ResetExtraction();
        _to.SelectedDateChanged += (_, _) => ResetExtraction();
        _last.TextChanged += (_, _) => ResetExtraction();
        _lot.SelectionChanged += (_, _) => { if (!_syncingMetadataChoices) ResetExtraction(); };
        _lot.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_syncingMetadataChoices) ResetExtraction(); }));
        _operator.SelectionChanged += (_, _) => { if (!_syncingMetadataChoices) ResetExtraction(); };
        _operator.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_syncingMetadataChoices) ResetExtraction(); }));
        _machine.SelectionChanged += (_, _) => { if (!_syncingMetadataChoices) ResetExtraction(); };
        _extract.Click += (_, _) => TryExtract();
        _items.SelectionChanged += (_, _) => ShowSelectedItem();
        _profileItemBox.SelectionChanged += (_, _) => { if (!_syncingProfileUi) RefreshProfileView(); };
        _profileModeBox.SelectionChanged += (_, _) => RefreshProfileView();
        rebin.Click += (_, _) => ShowSelectedItem();
        _export.Click += Export;
        _exportXlsx.Click += ExportXlsxClick;
        _exportQdas.Click += ExportQdasClick;
        _exportPng.Click += ExportChartClick;
        _exportReport.Click += ExportReportClick;
        _summary.Text = "尚未抽取数据"; _note.Text = "请选择程序、范围（及可选机体编号/批号/担当者），再点击「执行抽取」。读取本地记录不会采图或重新测量。";
        Loaded += async (_, _) => await LoadSource();
    }

    private static void Field(WrapPanel panel, string label, Control control) { var p = new StackPanel(); p.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#545F6D") }); p.Children.Add(control); panel.Children.Add(p); }
    private static DataGrid Grid() => new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, RowHeaderWidth = 0, RowHeight = 25, ColumnHeaderHeight = 26, Background = Brushes.White, BorderThickness = new Thickness(0) };
    private static void Add(DataGrid grid, string title, string property, double width, bool star = false) => grid.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(property), Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width) });

    private void RefreshMetadataChoices()
    {
        _syncingMetadataChoices = true;
        try
        {
            var prog = _program.SelectedItem as string;
            var subset = string.IsNullOrWhiteSpace(prog) ? _loaded.Records : _loaded.Records.Where(r => r.Run.ProgramName == prog);
            var lots = new[] { "" }.Concat(subset.Select(r => r.Run.LotNumber?.Trim() ?? "").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase)).ToArray();
            var ops = new[] { "" }.Concat(subset.Select(r => r.Run.OperatorName?.Trim() ?? "").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase)).ToArray();
            var prevMachine = _machine.SelectedItem as string;
            var machines = new[] { AllMachinesOption }.Concat(ProductionStatistics.MachineIds(_loaded.Records, prog)).ToArray();
            _lot.ItemsSource = lots;
            _operator.ItemsSource = ops;
            _machine.ItemsSource = machines;
            _machine.SelectedItem = prevMachine is not null && machines.Contains(prevMachine, StringComparer.OrdinalIgnoreCase)
                ? machines.First(m => string.Equals(m, prevMachine, StringComparison.OrdinalIgnoreCase))
                : AllMachinesOption;
        }
        finally
        {
            _syncingMetadataChoices = false;
        }
    }

    private void RestoreAllPrograms()
    {
        var old = _program.SelectedItem as string;
        var allProgs = _loaded.Records.Select(r => r.Run.ProgramName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        _program.ItemsSource = allProgs;
        if (old is not null && allProgs.Contains(old, StringComparer.Ordinal)) _program.SelectedItem = old;
        _dateSearchHint.Text = allProgs.Length > 0 ? $"全部 {allProgs.Length} 个程序" : "";
    }

    private int SearchProgramsByDate()
    {
        try
        {
            var from = _from.SelectedDate;
            var to = _to.SelectedDate;
            var matched = ProductionStatistics.ProgramsInDateRange(_loaded.Records, from, to);
            var old = _program.SelectedItem as string;
            _program.ItemsSource = matched;
            if (old is not null && matched.Contains(old, StringComparer.Ordinal))
                _program.SelectedItem = old;
            else if (matched.Count > 0)
                _program.SelectedIndex = 0;

            var rangeLabel = from is null && to is null
                ? "全部日期"
                : $"{(from?.ToString("yyyy-MM-dd") ?? "起始")} ～ {(to?.ToString("yyyy-MM-dd") ?? "至今")}";
            _dateSearchHint.Text = matched.Count > 0 ? $"已匹配 {matched.Count} 个程序" : "该日期无匹配程序";
            _source.Text = $"按日期搜索（{rangeLabel}）：共找到 {matched.Count} 个有测量记录的程序。";
            RefreshMetadataChoices();
            return matched.Count;
        }
        catch (Exception ex)
        {
            _dateSearchHint.Text = "日期范围无效";
            _source.Text = "按日期搜索失败：" + ex.Message;
            return 0;
        }
    }

    internal int SearchProgramsByDateForVerification(DateTime? fromDate, DateTime? toDate)
    {
        _from.SelectedDate = fromDate;
        _to.SelectedDate = toDate;
        return SearchProgramsByDate();
    }

    private async Task LoadSource()
    {
        _extract.IsEnabled = false; _export.IsEnabled = false; _exportPng.IsEnabled = false;
        try
        {
            var old = _program.SelectedItem as string; _loaded = await ProductionStatistics.LoadAsync(_directory);
            var allProgs = _loaded.Records.Select(r => r.Run.ProgramName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            _program.ItemsSource = allProgs;
            if (old is not null && _program.Items.Contains(old)) _program.SelectedItem = old;
            _dateSearchHint.Text = allProgs.Length > 0 ? $"共 {allProgs.Length} 个程序" : "";
            RefreshMetadataChoices();
            _source.Text = $"已读取 {_loaded.Records.Count} 次真实记录，跳过 {_loaded.InvalidFiles} 个无效文件。" + (_loaded.Error is null ? "" : " 读取提示：" + _loaded.Error);
            ResetExtraction();
        }
        catch (Exception ex) { _source.Text = "无法读取记录：" + ex.Message; ResetExtraction(); }
        finally { _extract.IsEnabled = true; _initialLoad.TrySetResult(true); }
    }

    private void ResetExtraction()
    {
        _selected = [];
        _excludedPaths.Clear();
        _items.ItemsSource = null;
        CurrentSeries = null;
        AllItemSummaries = [];
        CurrentProfileStatistics = null;
        _statistics.ItemsSource = null;
        _data.ItemsSource = null;
        _allSummaryGrid.ItemsSource = null;
        _trend.Series = _histogram.Series = null;
        _syncingProfileUi = true;
        _profileItemBox.ItemsSource = null;
        _syncingProfileUi = false;
        _profileChart.Result = null;
        _exportProfilePngBtn.IsEnabled = false;
        _export.IsEnabled = false;
        _exportXlsx.IsEnabled = false;
        _exportQdas.IsEnabled = false;
        _exportPng.IsEnabled = false;
        _exportReport.IsEnabled = false;
        _excludeStatus.Text = "";
        _summary.Text = "尚未抽取数据";
        _note.Text = "请选择测量设定程序和范围，点击「执行抽取」。";
    }

    private string? SelectedMachineIdFilter()
    {
        var m = (_machine.SelectedItem as string ?? "").Trim();
        return string.IsNullOrEmpty(m) || string.Equals(m, AllMachinesOption, StringComparison.OrdinalIgnoreCase) ? null : m;
    }

    private void TryExtract()
    {
        try
        {
            _excludedPaths.Clear();
            int? last = null; if (!string.IsNullOrWhiteSpace(_last.Text)) { if (!int.TryParse(_last.Text, out var n) || n <= 0) throw new ArgumentException("过去件数必须为正整数。"); last = n; }
            var lot = string.IsNullOrWhiteSpace(_lot.Text) ? null : _lot.Text.Trim();
            var op = string.IsNullOrWhiteSpace(_operator.Text) ? null : _operator.Text.Trim();
            var machine = SelectedMachineIdFilter();
            var filter = new StatisticsFilter(_program.SelectedItem as string ?? "", _from.SelectedDate, _to.SelectedDate, last, lot, op, machine);
            _selected = ProductionStatistics.Extract(_loaded.Records, filter);
            RefreshAllItemsSummary();
            RefreshProfileItems();
            _items.ItemsSource = new[] { new StatisticsItem("", "整体") }.Concat(ProductionStatistics.Items(ActiveRecords)).ToArray(); _items.SelectedIndex = 0;
            _excludeStatus.Text = _selected.Count > 0 ? $"当前参与统计 {_selected.Count} 笔记录（未剔除）" : "";
            if (_selected.Count == 0) _note.Text = "所选程序与筛选条件下没有生产记录。";
        }
        catch (Exception ex) { ResetExtraction(); _source.Text = "抽取未完成：" + ex.Message; }
    }

    private void RefreshAllItemsSummary()
    {
        var active = ActiveRecords;
        AllItemSummaries = active.Count > 0 ? ProductionStatistics.AnalyzeAllItems(active) : [];
        static string F(double? v, int dec = 4) => v?.ToString("0." + new string('#', dec), CultureInfo.InvariantCulture) ?? "—";
        _allSummaryGrid.ItemsSource = AllItemSummaries.Select(s => new AllItemRow(s.ItemName, s.Valid, $"{s.Ok}/{s.Ng}", F(s.Mean, 4), F(s.SampleStandardDeviation, 4), F(s.Cp, 3), F(s.Cpk, 3), s.Unit, s.CapabilityNote)).ToArray();
    }

    private void RefreshProfileItems(string? preferredItemId = null)
    {
        var active = ActiveRecords;
        var prevId = preferredItemId ?? (_profileItemBox.SelectedItem as StatisticsItem)?.Id;
        var eligible = ProductionStatistics.ProfileEligibleItems(active);
        _syncingProfileUi = true;
        _profileItemBox.ItemsSource = eligible;
        if (eligible.Count > 0)
            _profileItemBox.SelectedItem = eligible.FirstOrDefault(i => i.Id == prevId) ?? eligible[0];
        else
            _profileItemBox.SelectedItem = null;
        _syncingProfileUi = false;
        RefreshProfileView();
    }

    private ProfileStatisticsMode SelectedProfileMode() => _profileModeBox.SelectedIndex switch
    {
        1 => ProfileStatisticsMode.WithinTolerance,
        2 => ProfileStatisticsMode.NgDistribution,
        3 => ProfileStatisticsMode.DeviationDispersion,
        4 => ProfileStatisticsMode.DeviationSlope,
        _ => ProfileStatisticsMode.AllValues
    };

    private void RefreshProfileView()
    {
        if (_profileItemBox.SelectedItem is not StatisticsItem profItem || ActiveRecords.Count == 0)
        {
            CurrentProfileStatistics = null;
            _profileChart.Result = null;
            _exportProfilePngBtn.IsEnabled = false;
            return;
        }
        CurrentProfileStatistics = ProductionStatistics.AnalyzeProfile(ActiveRecords, profItem.Id);
        _profileChart.Mode = SelectedProfileMode();
        _profileChart.Result = CurrentProfileStatistics;
        _exportProfilePngBtn.IsEnabled = CurrentProfileStatistics.Stations.Count > 0;
    }

    public void SetProfileModeForVerification(ProfileStatisticsMode mode, string? itemId = null)
    {
        if (!string.IsNullOrWhiteSpace(itemId))
        {
            var match = _profileItemBox.Items.Cast<StatisticsItem>().FirstOrDefault(i => i.Id == itemId);
            if (match is not null) _profileItemBox.SelectedItem = match;
        }
        _profileModeBox.SelectedIndex = (int)mode;
        RefreshProfileView();
    }

    private void ExcludeSelectedPoint()
    {
        if (_data.SelectedItem is not PointRow row) return;
        var filePath = row.Point.FilePath;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            var active = ActiveRecords;
            var idx = row.Sequence - 1;
            if (idx < 0 || idx >= active.Count) return;
            filePath = active[idx].FilePath;
        }
        _excludedPaths.Add(ExclusionKey(filePath, row.Point.WorkpieceIndex));
        RefreshExcludedUi();
    }

    internal void ExcludeRecordForVerification(int activeIndex)
    {
        var active = ActiveRecords;
        if (activeIndex < 0 || activeIndex >= active.Count) throw new ArgumentOutOfRangeException(nameof(activeIndex));
        _excludedPaths.Add(active[activeIndex].FilePath);
        RefreshExcludedUi();
    }

    private void RefreshExcludedUi()
    {
        _excludeStatus.Text = _excludedPaths.Count == 0
            ? $"当前参与统计 {_selected.Count} 笔记录（未剔除）"
            : $"已临时剔除 {_excludedPaths.Count} 笔异常点，剩余 {ActiveRecords.Count}/{_selected.Count} 笔（不修改硬盘原始记录）";
        RefreshAllItemsSummary();
        RefreshProfileItems();
        ShowSelectedItem();
    }

    private void ExportAllItemsSummaryCsv()
    {
        if (AllItemSummaries.Count == 0) return;
        var name = string.Concat((AllItemSummaries[0].ProgramName + "-全项目能力汇总.csv").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "导出全项目 SPC 能力汇总 CSV", Filter = "CSV 文件|*.csv", FileName = name };
        if (dialog.ShowDialog(this) == true)
        {
            try { ProductionStatistics.ExportAllItemsCsv(AllItemSummaries, dialog.FileName); _source.Text = "已导出全项目能力汇总：" + dialog.FileName; }
            catch (Exception ex) { _source.Text = "导出失败：" + ex.Message; }
        }
    }

    private void ShowSelectedItem()
    {
        if (_items.SelectedItem is not StatisticsItem item) return;
        if (!int.TryParse(_bins.Text, out var binCount) || binCount is < 1 or > 100) { CurrentSeries = null; _statistics.ItemsSource = null; _data.ItemsSource = null; _trend.Series = _histogram.Series = null; _export.IsEnabled = _exportXlsx.IsEnabled = _exportQdas.IsEnabled = _exportPng.IsEnabled = _exportReport.IsEnabled = false; _summary.Text = "当前项目尚未更新"; _note.Text = "直方图分割数须为1～100。"; return; }
        CurrentSeries = ProductionStatistics.Analyze(ActiveRecords, item.Id, binCount); var s = CurrentSeries;
        _summary.Text = $"{s.ProgramName} / {s.ItemName}   |   总数 {s.Total}   有效 {s.Valid}   未测出 {s.Failed}   OK {s.Ok}   NG {s.Ng}";
        _note.Text = s.CapabilityNote + (_selected.Count == 0 ? " 当前范围没有数据。" : "");
        static string N(double? n) => n?.ToString("0.######", CultureInfo.InvariantCulture) ?? "—";
        _statistics.ItemsSource = new[] { new Metric("总测量次数", s.Total.ToString()), new Metric("有效测量/要素次数", s.Valid.ToString()), new Metric("有效标量值数", s.NumericCount.ToString()), new Metric("未测出/缺失次数", s.Failed.ToString()), new Metric("OK / NG", $"{s.Ok} / {s.Ng}"), new Metric("单位", s.IsOverall ? "累计合格率 %" : s.Unit), new Metric("设计值", N(s.Nominal)), new Metric("下限 / 上限", $"{N(s.LowerLimit)} / {N(s.UpperLimit)}"), new Metric("最小值 / 最大值", $"{N(s.Minimum)} / {N(s.Maximum)}"), new Metric("平均值", N(s.Mean)), new Metric("范围", s.Minimum is { } min && s.Maximum is { } max ? N(max - min) : "—"), new Metric("样本标准差 s（n−1）", N(s.SampleStandardDeviation)), new Metric("3s / 4s / 6s", $"{N(s.SampleStandardDeviation * 3)} / {N(s.SampleStandardDeviation * 4)} / {N(s.SampleStandardDeviation * 6)}"), new Metric("Cp（参考）", N(s.Cp)), new Metric("Cpk（参考）", N(s.Cpk)) };
        _data.ItemsSource = s.Points.Select(p => new PointRow(p)).ToArray(); _trend.Series = s; _histogram.Series = s;
        _export.IsEnabled = s.Total > 0; _exportXlsx.IsEnabled = s.Total > 0; _exportQdas.IsEnabled = s.Total > 0 && !s.IsOverall; _exportPng.IsEnabled = s.Total > 0; _exportReport.IsEnabled = s.Total > 0;

        // Auto-sync profile item if user clicked a profile-eligible item in the left list
        if (!string.IsNullOrEmpty(item.Id))
        {
            var profMatch = _profileItemBox.Items.Cast<StatisticsItem>().FirstOrDefault(i => i.Id == item.Id);
            if (profMatch is not null && (_profileItemBox.SelectedItem as StatisticsItem)?.Id != profMatch.Id)
            {
                _syncingProfileUi = true;
                _profileItemBox.SelectedItem = profMatch;
                _syncingProfileUi = false;
                RefreshProfileView();
            }
        }
    }

    public async Task<StatisticsSeries> ExtractForVerificationAsync(string programName, string? itemId = null, DateTime? fromDate = null, DateTime? toDate = null, string? lotNumber = null, string? operatorName = null, string? machineId = null)
    {
        await InitialLoad; _program.SelectedItem = programName; _from.SelectedDate = fromDate; _to.SelectedDate = toDate; _last.Clear();
        _lot.Text = lotNumber ?? ""; _operator.Text = operatorName ?? "";
        if (!string.IsNullOrWhiteSpace(machineId))
        {
            var mChoice = _machine.Items.Cast<string>().FirstOrDefault(x => string.Equals(x, machineId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (mChoice is not null) _machine.SelectedItem = mChoice;
        }
        else if (_machine.Items.Count > 0)
        {
            _machine.SelectedIndex = 0;
        }
        TryExtract();
        if (itemId is not null) _items.SelectedItem = _items.Items.Cast<StatisticsItem>().FirstOrDefault(i => i.Id == itemId);
        if (CurrentSeries is null || CurrentSeries.ProgramName != programName) throw new InvalidOperationException("未取得所选程序的统计数据。");
        return CurrentSeries;
    }

    public void SelectTabForVerification(int index) { if (index >= 0 && index < _tabs.Items.Count) _tabs.SelectedIndex = index; }

    public void ExportChartPng(string path, bool histogram)
    {
        RenderElementToPng(histogram ? _histogram : _trend, path, 820, 460);
    }

    public void ExportProfileChartPng(string path)
    {
        RenderElementToPng(_profileChart, path, 880, 480);
    }

    private static void RenderElementToPng(FrameworkElement element, string path, int minW, int minH)
    {
        var w = Math.Max(minW, (int)Math.Ceiling(element.ActualWidth));
        var h = Math.Max(minH, (int)Math.Ceiling(element.ActualHeight));
        if (element.ActualWidth < 10 || element.ActualHeight < 10)
        {
            element.Measure(new Size(w, h));
            element.Arrange(new Rect(0, 0, w, h));
        }
        element.UpdateLayout();
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private void ExportProfileChartClick(object sender, RoutedEventArgs e)
    {
        if (CurrentProfileStatistics is not { Stations.Count: > 0 } p) return;
        var modeName = ProfileStatisticsCanvas.ModeShortTitle(SelectedProfileMode());
        var name = string.Concat((p.ProgramName + "-" + p.ItemName + "-轮廓统计-" + modeName + ".png").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "导出轮廓统计图 PNG", Filter = "PNG 图像|*.png", FileName = name };
        if (dialog.ShowDialog(this) == true)
        {
            try { ExportProfileChartPng(dialog.FileName); _source.Text = "已导出轮廓统计图：" + dialog.FileName; }
            catch (Exception ex) { _source.Text = "导出轮廓统计图失败：" + ex.Message; }
        }
    }

    private void ExportChartClick(object sender, RoutedEventArgs e)
    {
        if (_tabs.SelectedIndex == 5 && CurrentProfileStatistics is { Stations.Count: > 0 })
        {
            ExportProfileChartClick(sender, e);
            return;
        }
        if (CurrentSeries is not { } s) return;
        var isHist = _tabs.SelectedIndex == 2;
        var label = isHist ? "直方图" : "趋势图";
        var name = string.Concat((s.ProgramName + "-" + s.ItemName + "-" + label + ".png").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "导出统计图表图像", Filter = "PNG 图像|*.png", FileName = name };
        if (dialog.ShowDialog(this) == true)
        {
            try { ExportChartPng(dialog.FileName, isHist); _source.Text = "已导出图表：" + dialog.FileName; }
            catch (Exception ex) { _source.Text = "导出图表失败：" + ex.Message; }
        }
    }

    public void ExportStatisticsReportHtml(string path)
    {
        if (CurrentSeries is not { } s || s.Total == 0) throw new InvalidOperationException("当前无统计数据可导出报告。");
        var tmpDir = Path.Combine(Path.GetTempPath(), "fm-stat-rep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var trendPath = Path.Combine(tmpDir, "trend.png");
            var histPath = Path.Combine(tmpDir, "hist.png");
            ExportChartPng(trendPath, false);
            ExportChartPng(histPath, true);
            LocalSettings? cfg = null;
            try { cfg = LocalSettingsStore.Load(); } catch { }
            var opts = new SingleReportOptions
            {
                Title = UiStrings.F("report.title.stats", $"{s.ProgramName} — {s.ItemName}"),
                CompanyName = cfg?.DefaultCompanyName ?? "",
                LengthDecimals = cfg?.LengthDecimals ?? 3,
                Language = UiStrings.CurrentLanguage,
                BrandTitle = UiStrings.CurrentLanguage == "zh-CN" ? AppTheme.BrandChineseTitle : AppTheme.BrandName
            };
            SingleMeasurementReport.WriteStatisticsHtml(s, path, trendPath, histPath, opts);
        }
        finally { try { Directory.Delete(tmpDir, true); } catch { } }
    }

    private void ExportReportClick(object sender, RoutedEventArgs e)
    {
        if (CurrentSeries is not { } s) return;
        var name = string.Concat((s.ProgramName + "-" + s.ItemName + "-统计报告.html").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "导出统计检验报告", Filter = "HTML 报告|*.html", FileName = name };
        if (dialog.ShowDialog(this) == true)
        {
            try { ExportStatisticsReportHtml(dialog.FileName); _source.Text = "已导出统计检验报告：" + dialog.FileName; }
            catch (Exception ex) { _source.Text = "导出报告失败：" + ex.Message; }
        }
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        if (CurrentSeries is not { } s) return; var name = s.ProgramName + "-" + s.ItemName + "-统计.csv"; name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "导出当前抽取范围的统计与明细", Filter = "CSV文件|*.csv", FileName = name };
        if (dialog.ShowDialog(this) == true) { try { ProductionStatistics.ExportCsv(s, dialog.FileName); _source.Text = "已导出：" + dialog.FileName; } catch (Exception ex) { _source.Text = "导出失败：" + ex.Message; } }
    }

    private void ExportXlsxClick(object sender, RoutedEventArgs e)
    {
        if (CurrentSeries is not { } s) return;
        var name = string.Concat((s.ProgramName + "-" + s.ItemName + "-统计.xlsx").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "导出统计 Excel 工作簿", Filter = "Excel 工作簿|*.xlsx", FileName = name };
        if (dialog.ShowDialog(this) == true) { try { ExportFormats.WriteStatisticsXlsx(s, dialog.FileName); _source.Text = "已导出 Excel：" + dialog.FileName; } catch (Exception ex) { _source.Text = "Excel 导出失败：" + ex.Message; } }
    }

    private void ExportQdasClick(object sender, RoutedEventArgs e)
    {
        if (CurrentSeries is not { } s) return;
        var name = string.Concat((s.ProgramName + "-" + s.ItemName + ".dfq").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "导出 Q-DAS SPC 文件", Filter = "Q-DAS ASCII 文件|*.dfq", FileName = name };
        if (dialog.ShowDialog(this) == true) { try { ExportFormats.WriteStatisticsQdasDfq(s, dialog.FileName); _source.Text = "已导出 Q-DAS：" + dialog.FileName; } catch (Exception ex) { _source.Text = "Q-DAS 导出失败：" + ex.Message; } }
    }

    private sealed record Metric(string Name, string Value);
    private sealed record AllItemRow(string ItemName, int Valid, string OkNg, string MeanText, string StdText, string CpText, string CpkText, string Unit, string Note);
    private sealed record PointRow(StatisticsPoint Point)
    {
        public int Sequence => Point.Sequence;
        public string TimeText => Point.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss");
        public string MachineId => string.IsNullOrEmpty(Point.MachineId) ? "—" : Point.MachineId;
        public string LotNumber => string.IsNullOrEmpty(Point.LotNumber) ? "—" : Point.LotNumber;
        public string SerialNumber => string.IsNullOrEmpty(Point.SerialNumber) ? "—" : Point.SerialNumber;
        public string OperatorName => string.IsNullOrEmpty(Point.OperatorName) ? "—" : Point.OperatorName;
        public string ValueText => Point.Value?.ToString("0.######", CultureInfo.InvariantCulture) ?? "—";
        public string Unit => Point.Unit;
        public string Verdict => Point.Verdict;
        public string Message => Point.Message;
    }
}

internal sealed class ProfileStatisticsCanvas : FrameworkElement
{
    private ProfileStatisticsResult? _result;
    private ProfileStatisticsMode _mode = ProfileStatisticsMode.AllValues;
    private Point? _hover;

    public ProfileStatisticsResult? Result
    {
        get => _result;
        set { _result = value; InvalidateVisual(); }
    }

    public ProfileStatisticsMode Mode
    {
        get => _mode;
        set { _mode = value; InvalidateVisual(); }
    }

    private static SolidColorBrush B(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    private static readonly Brush BgBrush = B("#0D1117");
    private static readonly Brush PlotBgBrush = B("#121923");
    private static readonly Brush FrameBrush = B("#2B394B");
    private static readonly Brush GridBrush = B("#1E2A38");
    private static readonly Brush AxisTextBrush = B("#8FA2B7");
    private static readonly Brush TitleBrush = B("#E8EEF5");
    private static readonly Brush ZeroLineBrush = B("#38BDF8");
    private static readonly Brush TolBrush = B("#F59E0B");
    private static readonly Brush EnvelopeFillBrush = B("#2438BDF8");
    private static readonly Brush WorstHaloBrush = B("#FF5252");

    public ProfileStatisticsCanvas()
    {
        MouseMove += (_, e) => { _hover = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _hover = null; InvalidateVisual(); };
    }

    internal static string ModeShortTitle(ProfileStatisticsMode mode) => mode switch
    {
        ProfileStatisticsMode.WithinTolerance => "公差内分布",
        ProfileStatisticsMode.NgDistribution => "NG处分布",
        ProfileStatisticsMode.DeviationDispersion => "偏离量分散",
        ProfileStatisticsMode.DeviationSlope => "偏离量倾斜度",
        _ => "全部测量值的分布"
    };

    private static string ModeFullTitle(ProfileStatisticsMode mode) => mode switch
    {
        ProfileStatisticsMode.WithinTolerance => "2: 公差内分布（公差带内偏离均值）",
        ProfileStatisticsMode.NgDistribution => "3: NG 处分布（各站位超差发生率 %）",
        ProfileStatisticsMode.DeviationDispersion => "4: 偏离量分散（各站位标准差 s）",
        ProfileStatisticsMode.DeviationSlope => "5: 偏离量倾斜度（首件→末件漂移斜率）",
        _ => "1: 全部测量值的分布（各站位均值与极值包络）"
    };

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 60 || h < 60) return;

        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));

        var res = _result;
        if (res is null || res.Stations.Count == 0)
        {
            var msg = res?.SummaryNote ?? "请先执行抽取并在上方选择具备轮廓/多点采样数据的项目";
            var ft = Format(msg, 12, AxisTextBrush);
            dc.DrawText(ft, new Point(Math.Max(16, (w - ft.Width) / 2), Math.Max(20, (h - ft.Height) / 2)));
            return;
        }

        const double left = 72;
        const double top = 40;
        const double rightLegendArea = 104;
        const double bottom = 52;
        var plotW = Math.Max(40, w - left - rightLegendArea);
        var plotH = Math.Max(40, h - top - bottom);
        var plotRect = new Rect(left, top, plotW, plotH);

        dc.DrawRectangle(PlotBgBrush, new Pen(FrameBrush, 1), plotRect);

        var stations = res.Stations;
        var n = stations.Count;

        // Extract primary metric per station based on mode
        var values = new double[n];
        for (var i = 0; i < n; i++)
        {
            var st = stations[i];
            values[i] = _mode switch
            {
                ProfileStatisticsMode.WithinTolerance => st.WithinTolMean,
                ProfileStatisticsMode.NgDistribution => st.NgRate * 100.0,
                ProfileStatisticsMode.DeviationDispersion => st.StdDev,
                ProfileStatisticsMode.DeviationSlope => st.SlopePerRun,
                _ => st.Mean
            };
        }

        // Compute Y range & color scale range
        double yMin, yMax, cMin, cMax;
        var diverging = _mode is ProfileStatisticsMode.AllValues or ProfileStatisticsMode.WithinTolerance or ProfileStatisticsMode.DeviationSlope;
        var unitSuffix = _mode switch
        {
            ProfileStatisticsMode.NgDistribution => "%",
            ProfileStatisticsMode.DeviationSlope => string.IsNullOrEmpty(res.Unit) ? "/次" : $"{res.Unit}/次",
            _ => res.Unit
        };

        if (_mode == ProfileStatisticsMode.NgDistribution)
        {
            yMin = 0;
            yMax = Math.Max(10.0, Math.Ceiling(values.Max() / 10.0) * 10.0);
            if (yMax > 100) yMax = 100;
            cMin = 0; cMax = Math.Max(1.0, yMax);
        }
        else if (_mode == ProfileStatisticsMode.DeviationDispersion)
        {
            yMin = 0;
            var mx = values.Max();
            yMax = mx > 1e-9 ? mx * 1.18 : 0.05;
            cMin = 0; cMax = Math.Max(1e-6, yMax);
        }
        else if (_mode == ProfileStatisticsMode.WithinTolerance && res.HasTolerance && res.LowerTolerance is double lt && res.UpperTolerance is double ut && ut > lt)
        {
            yMin = lt; yMax = ut;
            cMin = lt; cMax = ut;
        }
        else if (_mode == ProfileStatisticsMode.DeviationSlope)
        {
            var maxAbs = Math.Max(1e-6, values.Max(v => Math.Abs(v)));
            yMin = -maxAbs * 1.22; yMax = maxAbs * 1.22;
            cMin = -maxAbs; cMax = maxAbs;
        }
        else
        {
            var mn = stations.Min(s => s.Min);
            var mx = stations.Max(s => s.Max);
            if (res.LowerTolerance is double lowT) mn = Math.Min(mn, lowT);
            if (res.UpperTolerance is double upT) mx = Math.Max(mx, upT);
            var maxAbs = Math.Max(1e-6, Math.Max(Math.Abs(mn), Math.Abs(mx)));
            if (mx - mn < 1e-9) { mn -= 0.01; mx += 0.01; }
            else { var pad = (mx - mn) * 0.12; mn -= pad; mx += pad; }
            yMin = mn; yMax = mx;
            cMin = -maxAbs; cMax = maxAbs;
        }

        double MapX(int idx) => n == 1 ? left + plotW * 0.5 : left + plotW * idx / (n - 1);
        double MapY(double v) => top + plotH - (Math.Clamp(v, yMin, yMax) - yMin) / Math.Max(1e-12, yMax - yMin) * plotH;

        // Horizontal grid & Y axis ticks
        var gridPen = new Pen(GridBrush, 1);
        for (var g = 0; g <= 4; g++)
        {
            var v = yMin + (yMax - yMin) * g / 4.0;
            var y = top + plotH - plotH * g / 4.0;
            dc.DrawLine(gridPen, new Point(left, y), new Point(left + plotW, y));
            var lbl = Format(v.ToString("0.###", CultureInfo.InvariantCulture), 9.5, AxisTextBrush);
            dc.DrawText(lbl, new Point(Math.Max(4, left - lbl.Width - 6), y - lbl.Height * 0.5));
        }

        // Vertical station gridlines
        var vGridSteps = Math.Min(6, Math.Max(2, n - 1));
        for (var g = 0; g <= vGridSteps; g++)
        {
            var idx = (int)Math.Round(g * (n - 1) / (double)vGridSteps);
            var x = MapX(idx);
            dc.DrawLine(gridPen, new Point(x, top), new Point(x, top + plotH));
            var lbl = Format(stations[idx].PositionLabel, 9.5, AxisTextBrush);
            dc.DrawText(lbl, new Point(x - lbl.Width * 0.5, top + plotH + 6));
        }

        // Zero baseline (for signed modes)
        if (diverging && yMin < 0 && yMax > 0)
        {
            var zy = MapY(0);
            dc.DrawLine(new Pen(ZeroLineBrush, 1.0) { DashStyle = DashStyles.Dash }, new Point(left, zy), new Point(left + plotW, zy));
        }

        // Tolerance band dashed lines (Modes 1 & 2)
        if (_mode is ProfileStatisticsMode.AllValues or ProfileStatisticsMode.WithinTolerance && res.HasTolerance)
        {
            var tolPen = new Pen(TolBrush, 1.25) { DashStyle = DashStyles.Dash };
            if (res.UpperTolerance is double ut && ut >= yMin - 1e-9 && ut <= yMax + 1e-9)
            {
                var uy = MapY(ut);
                dc.DrawLine(tolPen, new Point(left, uy), new Point(left + plotW, uy));
                dc.DrawText(Format($"+TOL {ut:+0.####;-0.####;0}", 9.5, TolBrush), new Point(left + 6, Math.Max(top + 2, uy - 14)));
            }
            if (res.LowerTolerance is double lt && lt >= yMin - 1e-9 && lt <= yMax + 1e-9)
            {
                var ly = MapY(lt);
                dc.DrawLine(tolPen, new Point(left, ly), new Point(left + plotW, ly));
                dc.DrawText(Format($"-TOL {lt:+0.####;-0.####;0}", 9.5, TolBrush), new Point(left + 6, Math.Min(top + plotH - 14, ly + 2)));
            }
        }

        // Shaded Min-Max envelope in Mode 1 (AllValues)
        if (_mode == ProfileStatisticsMode.AllValues && n >= 2)
        {
            var envGeo = new StreamGeometry();
            using (var ctx = envGeo.Open())
            {
                ctx.BeginFigure(new Point(MapX(0), MapY(stations[0].Max)), true, true);
                for (var i = 1; i < n; i++) ctx.LineTo(new Point(MapX(i), MapY(stations[i].Max)), false, false);
                for (var i = n - 1; i >= 0; i--) ctx.LineTo(new Point(MapX(i), MapY(stations[i].Min)), false, false);
            }
            envGeo.Freeze();
            dc.DrawGeometry(EnvelopeFillBrush, null, envGeo);
        }

        // Color-coded curve & station points
        var pts = new Point[n];
        var cols = new Color[n];
        for (var i = 0; i < n; i++)
        {
            pts[i] = new Point(MapX(i), MapY(values[i]));
            cols[i] = MapColor(values[i], cMin, cMax, diverging);
        }

        // Stems for NG distribution, dispersion, and slope
        if (_mode is ProfileStatisticsMode.NgDistribution or ProfileStatisticsMode.DeviationDispersion or ProfileStatisticsMode.DeviationSlope)
        {
            var baseY = MapY(0);
            var barW = Math.Max(2.0, Math.Min(10.0, plotW / Math.Max(1, n) * 0.58));
            for (var i = 0; i < n; i++)
            {
                var c = cols[i];
                var fill = new SolidColorBrush(Color.FromArgb(145, c.R, c.G, c.B));
                fill.Freeze();
                var yTop = Math.Min(baseY, pts[i].Y);
                var barH = Math.Abs(pts[i].Y - baseY);
                if (barH >= 0.5)
                    dc.DrawRectangle(fill, null, new Rect(pts[i].X - barW * 0.5, yTop, barW, barH));
            }
        }

        // Connecting colored polyline segments
        for (var i = 1; i < n; i++)
        {
            var segBrush = new SolidColorBrush(cols[i]);
            segBrush.Freeze();
            dc.DrawLine(new Pen(segBrush, 2.0), pts[i - 1], pts[i]);
        }

        // Station scatter dots
        var dotR = n > 80 ? 2.4 : 3.2;
        for (var i = 0; i < n; i++)
        {
            var b = new SolidColorBrush(cols[i]);
            b.Freeze();
            dc.DrawEllipse(b, null, pts[i], dotR, dotR);
        }

        // Worst-point callout
        var worstIdx = 0;
        var worstScore = double.NegativeInfinity;
        for (var i = 0; i < n; i++)
        {
            var score = diverging ? Math.Abs(values[i]) : values[i];
            if (score > worstScore) { worstScore = score; worstIdx = i; }
        }
        var wPt = pts[worstIdx];
        var wSt = stations[worstIdx];
        dc.DrawEllipse(null, new Pen(WorstHaloBrush, 1.8), wPt, 6.5, 6.5);
        var worstValStr = _mode == ProfileStatisticsMode.NgDistribution
            ? $"{values[worstIdx]:0.#}%"
            : $"{values[worstIdx]:+0.####;-0.####;0} {unitSuffix}".Trim();
        var worstLabel = Format($"极值站位 {wSt.PositionLabel} : {worstValStr}", 10, B("#FF8080"));
        var wx = Math.Clamp(wPt.X + 10, left + 4, Math.Max(left + 4, left + plotW - worstLabel.Width - 6));
        var wy = Math.Clamp(wPt.Y - 20, top + 4, Math.Max(top + 4, top + plotH - worstLabel.Height - 4));
        dc.DrawRoundedRectangle(B("#D8131A24"), new Pen(WorstHaloBrush, 0.8), new Rect(wx - 4, wy - 2, worstLabel.Width + 8, worstLabel.Height + 4), 2, 2);
        dc.DrawText(worstLabel, new Point(wx, wy));

        // Right-side Color Scale Bar Legend
        DrawColorScaleLegend(dc, left + plotW + 16, top, 16, plotH, cMin, cMax, diverging, unitSuffix);

        // Header & Footer
        dc.DrawText(Format($"{res.ItemName}  ·  {ModeFullTitle(_mode)}", 11.5, TitleBrush), new Point(left, 10));
        var subFoot = Format(res.SummaryNote, 10, AxisTextBrush);
        dc.DrawText(subFoot, new Point(left, h - 20));

        // Interactive hover crosshair & tooltip
        if (_hover is { } hp && plotRect.Contains(hp))
        {
            var nearest = Math.Clamp((int)Math.Round((hp.X - left) / Math.Max(1e-9, plotW) * (n - 1)), 0, n - 1);
            var nPt = pts[nearest];
            var st = stations[nearest];
            dc.DrawLine(new Pen(B("#8838BDF8"), 1) { DashStyle = DashStyles.Dash }, new Point(nPt.X, top), new Point(nPt.X, top + plotH));
            dc.DrawEllipse(null, new Pen(B("#EA8322"), 2), nPt, 5.5, 5.5);
            var tip = $"站位 {st.PositionLabel}（{st.SampleCount} 次）\n" +
                      $"均值：{st.Mean:+0.####;-0.####;0} {res.Unit}   极值：[{st.Min:+0.###;-0.###;0}, {st.Max:+0.###;-0.###;0}]\n" +
                      $"NG 率：{st.NgRate:P1} ({st.NgCount}/{st.SampleCount})   分散 s：{st.StdDev:0.####}\n" +
                      $"漂移斜率：{st.SlopePerRun:+0.####;-0.####;0}/次（总漂移 {st.TotalDrift:+0.####;-0.####;0}）";
            DrawTooltip(dc, nPt, tip);
        }
    }

    private void DrawColorScaleLegend(DrawingContext dc, double x, double y, double barW, double barH, double cMin, double cMax, bool diverging, string unit)
    {
        const int steps = 48;
        var segH = barH / steps;
        for (var i = 0; i < steps; i++)
        {
            var frac = 1.0 - (i + 0.5) / steps;
            var val = cMin + (cMax - cMin) * frac;
            var col = MapColor(val, cMin, cMax, diverging);
            var br = new SolidColorBrush(col);
            br.Freeze();
            dc.DrawRectangle(br, null, new Rect(x, y + i * segH, barW, segH + 0.6));
        }
        dc.DrawRectangle(null, new Pen(FrameBrush, 1), new Rect(x, y, barW, barH));

        var tx = x + barW + 6;
        dc.DrawText(Format(cMax.ToString("0.###", CultureInfo.InvariantCulture), 9.5, AxisTextBrush), new Point(tx, y - 5));
        var mid = diverging ? 0.0 : 0.5 * (cMin + cMax);
        dc.DrawText(Format(mid.ToString("0.###", CultureInfo.InvariantCulture), 9.5, AxisTextBrush), new Point(tx, y + barH * 0.5 - 6));
        dc.DrawText(Format(cMin.ToString("0.###", CultureInfo.InvariantCulture), 9.5, AxisTextBrush), new Point(tx, y + barH - 9));
        if (!string.IsNullOrWhiteSpace(unit))
            dc.DrawText(Format(unit, 9.5, TitleBrush), new Point(x, y - 18));
    }

    private static Color MapColor(double value, double min, double max, bool diverging)
    {
        var t = Math.Clamp((value - min) / Math.Max(1e-12, max - min), 0.0, 1.0);
        if (diverging)
        {
            // Blue (#2563EB) -> Cyan (#06B6D4) -> Green (#22C55E) -> Yellow (#FACC15) -> Red (#EF4444)
            return t switch
            {
                < 0.25 => LerpColor(Color.FromRgb(37, 99, 235), Color.FromRgb(6, 182, 212), t / 0.25),
                < 0.50 => LerpColor(Color.FromRgb(6, 182, 212), Color.FromRgb(34, 197, 94), (t - 0.25) / 0.25),
                < 0.75 => LerpColor(Color.FromRgb(34, 197, 94), Color.FromRgb(250, 204, 21), (t - 0.50) / 0.25),
                _ => LerpColor(Color.FromRgb(250, 204, 21), Color.FromRgb(239, 68, 68), (t - 0.75) / 0.25)
            };
        }
        // Heat scale: Green (#22C55E) -> Yellow (#FACC15) -> Orange (#F97316) -> Red (#EF4444)
        return t switch
        {
            < 0.33 => LerpColor(Color.FromRgb(34, 197, 94), Color.FromRgb(250, 204, 21), t / 0.33),
            < 0.66 => LerpColor(Color.FromRgb(250, 204, 21), Color.FromRgb(249, 115, 22), (t - 0.33) / 0.33),
            _ => LerpColor(Color.FromRgb(249, 115, 22), Color.FromRgb(239, 68, 68), (t - 0.66) / 0.34)
        };
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    private void DrawTooltip(DrawingContext dc, Point anchor, string content)
    {
        var ft = Format(content, 10, Brushes.White);
        var w = ft.Width + 14; var h = ft.Height + 10;
        var x = anchor.X + 12 + w > ActualWidth - 10 ? Math.Max(8, anchor.X - w - 12) : anchor.X + 12;
        var y = Math.Clamp(anchor.Y - h - 8, 8, Math.Max(8, ActualHeight - h - 8));
        dc.DrawRoundedRectangle(B("#E8171F2A"), new Pen(B("#38BDF8"), 1), new Rect(x, y, w, h), 3, 3);
        dc.DrawText(ft, new Point(x + 7, y + 5));
    }

    private FormattedText Format(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}

internal sealed class StatisticsChart : FrameworkElement
{
    private readonly bool _histogram;
    private StatisticsSeries? _series;
    private bool _autoFitDataRange;
    private Point? _hover;
    public StatisticsSeries? Series { get => _series; set { _series = value; InvalidateVisual(); } }
    public bool AutoFitDataRange { get => _autoFitDataRange; set { _autoFitDataRange = value; InvalidateVisual(); } }
    private static SolidColorBrush B(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public StatisticsChart(bool histogram)
    {
        _histogram = histogram;
        MouseMove += (_, e) => { _hover = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _hover = null; InvalidateVisual(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var s = _series; if (s is null || s.Total == 0) { Text(dc, "没有可显示的数据", 20, 20, Brushes.SlateGray); return; }
        var left = 68d; var top = 36d; var width = Math.Max(1, ActualWidth - left - 28); var height = Math.Max(1, ActualHeight - top - 52);
        var axis = new Pen(B("#4A5563"), 1.2);
        var gridPen = new Pen(B("#E5EAF0"), 1);

        // Engineering plot frame
        dc.DrawRectangle(B("#FCFDFF"), new Pen(B("#CFD6DF"), 1), new Rect(left, top, width, height));
        Text(dc, s.ItemName + " · " + (_histogram ? "直方图（次数）" : s.IsOverall ? "累计合格率（%）" : "测量值（" + s.Unit + "）"), left, 10, B("#242D38"), 12);

        if (_histogram)
        {
            if (s.Histogram.Count == 0) { Text(dc, "单位不一致或没有有效测量值", left + 12, top + 20, Brushes.SlateGray); return; }
            var maximum = Math.Max(1, s.Histogram.Max(b => b.Count)); var step = width / s.Histogram.Count;
            for (var g = 1; g <= 4; g++) { var gy = top + height - height * g / 4; dc.DrawLine(gridPen, new Point(left, gy), new Point(left + width, gy)); }
            var barFill = B("#3B97E3"); var barHoverFill = B("#1E6FC0"); var barBorder = new Pen(B("#1D62A6"), 1);
            int hoveredBin = -1;
            if (_hover is { } hv && hv.X >= left && hv.X <= left + width && hv.Y >= top && hv.Y <= top + height)
                hoveredBin = Math.Clamp((int)((hv.X - left) / step), 0, s.Histogram.Count - 1);
            for (var i = 0; i < s.Histogram.Count; i++)
            {
                var bin = s.Histogram[i]; var h = height * bin.Count / maximum; var x = left + i * step + 2;
                if (h > 0) dc.DrawRectangle(i == hoveredBin ? barHoverFill : barFill, barBorder, new Rect(x, top + height - h, Math.Max(2, step - 4), h));
                if (s.Histogram.Count <= 16 && bin.Count > 0) Text(dc, bin.Count.ToString(), x + 2, Math.Max(top + 2, top + height - h - 16), B("#25303D"), 10);
            }
            dc.DrawLine(axis, new Point(left, top), new Point(left, top + height)); dc.DrawLine(axis, new Point(left, top + height), new Point(left + width, top + height));
            Text(dc, maximum.ToString(), 8, top - 6, B("#566170"), 10); Text(dc, "0", 24, top + height - 8, B("#566170"), 10);
            Text(dc, s.Histogram[0].Label, left, top + height + 8, B("#566170"), 10);
            if (s.Histogram.Count > 1) Text(dc, s.Histogram[^1].Label, Math.Max(left + 100, left + width - 130), top + height + 8, B("#566170"), 10);
            if (hoveredBin >= 0)
            {
                var hb = s.Histogram[hoveredBin];
                var pct = s.Valid > 0 ? 100.0 * hb.Count / Math.Max(1, s.Total) : 0;
                DrawTooltip(dc, _hover!.Value, $"区间：{hb.Label}\n频数：{hb.Count}（{pct:0.0}%）");
            }
            return;
        }

        var finite = s.Points.Where(p => p.TrendValue is { } v && double.IsFinite(v)).Select(p => p.TrendValue!.Value).ToList();
        if (finite.Count == 0) { Text(dc, "没有有效测量值；未测出不会绘为0。", left + 12, top + 20, Brushes.SlateGray); return; }
        var min = s.IsOverall ? 0 : finite.Min(); var max = s.IsOverall ? 100 : finite.Max();
        if (!s.IsOverall && !_autoFitDataRange) { if (s.LowerLimit is { } lower) { min = Math.Min(min, lower); max = Math.Max(max, lower); } if (s.UpperLimit is { } upper) { min = Math.Min(min, upper); max = Math.Max(max, upper); } }
        if (min == max) { var pad = Math.Max(.01, Math.Abs(min) * .01); min -= pad; max += pad; }
        else if (!s.IsOverall) { var pad = (max - min) * 0.08; min -= pad; max += pad; }
        var range = max - min; double Y(double value) => top + height - (value - min) / range * height;
        for (var i = 0; i <= 4; i++) { var v = min + range * i / 4; var y = Y(v); dc.DrawLine(gridPen, new Point(left, y), new Point(left + width, y)); Text(dc, v.ToString("0.###", CultureInfo.InvariantCulture), 4, y - 7, B("#566170"), 10); }
        if (!s.IsOverall)
        {
            var limitPen = new Pen(B("#D83B3B"), 1.2) { DashStyle = DashStyles.Dash };
            var plotBottom = top + height;
            if (s.UpperLimit is { } upper)
            {
                var uy = Y(upper);
                if (uy >= top && uy <= plotBottom)
                {
                    dc.DrawLine(limitPen, new Point(left, uy), new Point(left + width, uy));
                    Text(dc, "公差上限", left + width - 54, Math.Max(top + 2, uy - 15), B("#C42B2B"), 9.5);
                }
            }
            if (s.LowerLimit is { } lower)
            {
                var ly = Y(lower);
                if (ly >= top && ly <= plotBottom)
                {
                    dc.DrawLine(limitPen, new Point(left, ly), new Point(left + width, ly));
                    Text(dc, "公差下限", left + width - 54, Math.Min(plotBottom - 14, Math.Max(top + 2, ly - 15)), B("#C42B2B"), 9.5);
                }
            }
            if (s.Mean is { } mean)
            {
                var my = Y(mean);
                if (my >= top && my <= plotBottom)
                    dc.DrawLine(new Pen(B("#2E9B4B"), 1) { DashStyle = DashStyles.Dot }, new Point(left, my), new Point(left + width, my));
            }
        }
        dc.DrawLine(axis, new Point(left, top), new Point(left, top + height)); dc.DrawLine(axis, new Point(left, top + height), new Point(left + width, top + height));
        Point? previous = null; var line = new Pen(B("#2C7FD0"), 2);
        var plotted = new List<(Point Pos, StatisticsPoint Row)>();
        for (var i = 0; i < s.Points.Count; i++)
        {
            var row = s.Points[i]; if (row.TrendValue is not { } value) { previous = null; continue; }
            var point = new Point(left + (s.Points.Count == 1 ? width / 2 : width * i / (s.Points.Count - 1)), Y(value));
            if (previous is { } p) dc.DrawLine(line, p, point);
            dc.DrawEllipse(row.Verdict == "NG" ? B("#D83B3B") : B("#2C7FD0"), new Pen(Brushes.White, 1), point, 3.6, 3.6);
            plotted.Add((point, row));
            previous = point;
        }
        Text(dc, "1", left, top + height + 8, B("#566170"), 10); Text(dc, s.Total.ToString(), left + width - 20, top + height + 8, B("#566170"), 10); Text(dc, "测量序号（未测出保留间隔）", left + width / 2 - 80, top + height + 8, B("#566170"), 10);

        // Interactive hover cursor & tooltip readout
        if (_hover is { } hp && plotted.Count > 0 && hp.X >= left - 8 && hp.X <= left + width + 8 && hp.Y >= top - 8 && hp.Y <= top + height + 8)
        {
            var nearest = plotted.OrderBy(p => Math.Abs(p.Pos.X - hp.X)).First();
            var crossPen = new Pen(B("#882C7FD0"), 1) { DashStyle = DashStyles.Dash };
            dc.DrawLine(crossPen, new Point(nearest.Pos.X, top), new Point(nearest.Pos.X, top + height));
            dc.DrawEllipse(Brushes.Transparent, new Pen(B("#EA8322"), 2), nearest.Pos, 6, 6);
            var r = nearest.Row;
            var valStr = r.TrendValue?.ToString("0.####", CultureInfo.InvariantCulture) ?? "—";
            var meta = string.IsNullOrEmpty(r.LotNumber) ? "" : $"\n批号：{r.LotNumber}";
            if (!string.IsNullOrEmpty(r.MachineId)) meta += $"\n机体：{r.MachineId}";
            DrawTooltip(dc, nearest.Pos, $"#{r.Sequence}  {valStr} {r.Unit} ({r.Verdict})\n{r.Timestamp.ToOffset(TimeSpan.FromHours(8)):MM-dd HH:mm:ss}{meta}");
        }
    }

    private void DrawTooltip(DrawingContext dc, Point anchor, string content)
    {
        var ft = new FormattedText(content, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 10.5, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var w = ft.Width + 14; var h = ft.Height + 10;
        var x = anchor.X + 12 + w > ActualWidth - 10 ? Math.Max(8, anchor.X - w - 12) : anchor.X + 12;
        var y = Math.Clamp(anchor.Y - h - 8, 8, Math.Max(8, ActualHeight - h - 8));
        dc.DrawRoundedRectangle(B("#E01E242C"), new Pen(B("#2C7FD0"), 1), new Rect(x, y, w, h), 3, 3);
        dc.DrawText(ft, new Point(x + 7, y + 5));
    }

    private void Text(DrawingContext dc, string text, double x, double y, Brush brush, double size = 12) =>
        dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(x, y));
}
