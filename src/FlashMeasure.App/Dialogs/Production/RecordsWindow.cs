using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>instrument layout spec read-only measurement record browser with filtering, report preview, and summary CSV export.</summary>
public sealed class RecordsWindow : Window
{
    private readonly TaskCompletionSource<bool> _initialLoad = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task InitialLoad => _initialLoad.Task;
    internal int RecordCount => _runs.Items.Count;
    internal int DetailCount => _items.Items.Count;
    private readonly string _directory;
    private List<RecordRow> _allRecords = [];
    private int _invalidCount;
    private readonly ComboBox _programFilter = new() { Width = 200, Height = 24 };
    private readonly ComboBox _verdictFilter = new() { Width = 100, Height = 24 };
    private readonly TextBox _keywordBox = new() { Width = 180, Height = 24, Padding = new Thickness(5, 1, 5, 1) };
    private readonly DataGrid _runs = Grid();
    private readonly DataGrid _items = Grid();
    private readonly TextBlock _status = new() { Foreground = Hex("#A4AEBC"), FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Hex("#1F262E"), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _path = new() { Foreground = Hex("#576270"), FontSize = 10.5, TextWrapping = TextWrapping.Wrap };
    private readonly Button _refresh = new() { Content = "刷新记录", Padding = new Thickness(12, 4, 12, 4), FontSize = 11 };
    private readonly Button _exportSummaryBtn = new() { Content = "导出筛选汇总 CSV", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
    private readonly Button _reportBtn = new() { Content = "预览 / 导出报告", Padding = new Thickness(11, 4, 11, 4), Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
    private readonly Button _segmentsBtn = new() { Content = "查看项目逐段明细", Padding = new Thickness(11, 4, 11, 4), IsEnabled = false };
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public RecordsWindow(string recordsDirectory)
    {
        _directory = Path.GetFullPath(recordsDirectory);
        Title = "测量记录";
        AppTheme.ApplyWorkAreaBounds(this, 1220, 780, 920, 580);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 7, 14, 7)
        };
        var topDock = new DockPanel();
        DockPanel.SetDock(_refresh, Dock.Right); topDock.Children.Add(_refresh);
        var heading = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) });
        titleRow.Children.Add(new TextBlock { Text = "测量记录浏览", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        heading.Children.Add(titleRow);
        _status.Margin = new Thickness(13, 2, 0, 0);
        heading.Children.Add(_status);
        topDock.Children.Add(heading);
        topBar.Child = topDock;
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);
        _status.Text = "正在读取本地记录…";

        var root = new System.Windows.Controls.Grid { Margin = new Thickness(10, 8, 10, 8) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(220) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.Children.Add(root);

        // Filter Strip
        var filterBar = new Border { Background = Hex("#EDF0F4"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 0, 6) };
        var fStack = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        fStack.Children.Add(new TextBlock { Text = "程序：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Hex("#3A4552"), Margin = new Thickness(0, 0, 4, 0) });
        fStack.Children.Add(_programFilter);
        fStack.Children.Add(new TextBlock { Text = "判定：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Hex("#3A4552"), Margin = new Thickness(12, 0, 4, 0) });
        _verdictFilter.ItemsSource = new[] { "全部", "OK", "警告OK", "NG", "未测出" };
        _verdictFilter.SelectedIndex = 0;
        fStack.Children.Add(_verdictFilter);
        fStack.Children.Add(new TextBlock { Text = "关键字（批号/担当者/图像）：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Hex("#3A4552"), Margin = new Thickness(12, 0, 4, 0) });
        fStack.Children.Add(_keywordBox);
        var clearBtn = new Button { Content = "重置筛选", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(8, 0, 0, 0), FontSize = 11 };
        clearBtn.Click += (_, _) => { _programFilter.SelectedIndex = 0; _verdictFilter.SelectedIndex = 0; _keywordBox.Clear(); };
        fStack.Children.Add(clearBtn);
        filterBar.Child = fStack;
        root.Children.Add(filterBar);

        Add(_runs, "时间", "TimeText", 150); Add(_runs, "测量程序", "ProgramName", 200);
        Add(_runs, "批号", "LotNumber", 95); Add(_runs, "串行", "SerialNumber", 62); Add(_runs, "担当者", "OperatorName", 70);
        Add(_runs, "件数", "WorkpieceCountText", 50);
        Add(_runs, "整体判定", "Verdict", 78); Add(_runs, "待测图像", "ImageName", 1, true);
        Add(_runs, "定位分数", "ScoreText", 76);
        ApplyVerdictRowStyle(_runs, "Verdict");
        System.Windows.Controls.Grid.SetRow(_runs, 1); root.Children.Add(_runs);

        var detailBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 8, 0, 6) };
        var detailDock = new DockPanel();
        var detailBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _reportBtn.Click += (_, _) => OpenSelectedReport();
        _segmentsBtn.Click += (_, _) => OpenSelectedDetails();
        detailBtns.Children.Add(_reportBtn); detailBtns.Children.Add(_segmentsBtn);
        DockPanel.SetDock(detailBtns, Dock.Right); detailDock.Children.Add(detailBtns);
        var detailInfo = new StackPanel();
        _detail.Text = "请选择一条测量记录"; detailInfo.Children.Add(_detail);
        _path.Margin = new Thickness(0, 2, 10, 0); detailInfo.Children.Add(_path);
        detailDock.Children.Add(detailInfo);
        detailBar.Child = detailDock;
        System.Windows.Controls.Grid.SetRow(detailBar, 2); root.Children.Add(detailBar);

        Add(_items, "测量项目", "Name", 180); Add(_items, "测量值", "ValueText", 105);
        Add(_items, "单位", "Unit", 55); Add(_items, "下限", "LowerText", 95);
        Add(_items, "上限", "UpperText", 95); Add(_items, "判定", "Verdict", 80);
        Add(_items, "说明", "Message", 1, true);
        ApplyVerdictRowStyle(_items, "Verdict");
        System.Windows.Controls.Grid.SetRow(_items, 3); root.Children.Add(_items);

        var footerBar = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 5, 8, 5), Margin = new Thickness(0, 8, 0, 0) };
        var footerDock = new DockPanel();
        var closeBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 4, 14, 4) };
        DockPanel.SetDock(closeBtn, Dock.Right); footerDock.Children.Add(closeBtn);
        _exportSummaryBtn.Click += ExportSummaryClick;
        DockPanel.SetDock(_exportSummaryBtn, Dock.Right); footerDock.Children.Add(_exportSummaryBtn);
        footerDock.Children.Add(new TextBlock { Text = "只读浏览，不采图、不重新测量  |  记录目录：" + _directory, Foreground = Hex("#525C68"), FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        footerBar.Child = footerDock;
        System.Windows.Controls.Grid.SetRow(footerBar, 4); root.Children.Add(footerBar);

        _programFilter.SelectionChanged += (_, _) => ApplyFilter();
        _verdictFilter.SelectionChanged += (_, _) => ApplyFilter();
        _keywordBox.TextChanged += (_, _) => ApplyFilter();
        _runs.SelectionChanged += (_, _) => ShowSelection();
        _runs.MouseDoubleClick += (_, _) => { if (_runs.SelectedItem is RecordRow) OpenSelectedReport(); };
        _items.SelectionChanged += (_, _) => _segmentsBtn.IsEnabled = _runs.SelectedItem is RecordRow && _items.SelectedItem is ItemRow;
        _items.MouseDoubleClick += (_, _) => OpenSelectedDetails();
        _refresh.Click += async (_, _) => await LoadRecords();
        Loaded += async (_, _) => await LoadRecords();
    }

    private static void ApplyVerdictRowStyle(DataGrid grid, string prop)
    {
        var style = new Style(typeof(DataGridRow));
        var ng = new DataTrigger { Binding = new Binding(prop), Value = "NG" };
        ng.Setters.Add(new Setter(ForegroundProperty, Hex("#C42B2B"))); ng.Setters.Add(new Setter(BackgroundProperty, Hex("#FFF1F1")));
        var ok = new DataTrigger { Binding = new Binding(prop), Value = "OK" };
        ok.Setters.Add(new Setter(ForegroundProperty, Hex("#14704E")));
        var warn = new DataTrigger { Binding = new Binding(prop), Value = "警告OK" };
        warn.Setters.Add(new Setter(ForegroundProperty, Hex("#9C7500"))); warn.Setters.Add(new Setter(BackgroundProperty, Hex("#FFFBE6")));
        var fail = new DataTrigger { Binding = new Binding(prop), Value = "未测出" };
        fail.Setters.Add(new Setter(ForegroundProperty, Hex("#9E6A0E"))); fail.Setters.Add(new Setter(BackgroundProperty, Hex("#FFF8E6")));
        style.Triggers.Add(ng); style.Triggers.Add(ok); style.Triggers.Add(warn); style.Triggers.Add(fail);
        grid.RowStyle = style;
    }

    private static DataGrid Grid() => new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single,
        SelectionUnit = DataGridSelectionUnit.FullRow, RowHeaderWidth = 0,
        RowHeight = 26, ColumnHeaderHeight = 27
    };

    private static void Add(DataGrid grid, string title, string property, double width, bool star = false) =>
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = title, Binding = new Binding(property),
            Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width), MinWidth = star ? 150 : 40
        });

    private async Task LoadRecords()
    {
        _refresh.IsEnabled = false; _status.Text = "正在读取本地记录…";
        try
        {
            var loaded = await Task.Run(() =>
            {
                var records = new List<RecordRow>(); var invalid = 0;
                if (!Directory.Exists(_directory)) return (records, invalid);
                foreach (var file in Directory.EnumerateFiles(_directory, "*.json", SearchOption.AllDirectories))
                {
                    try
                    {
                        var text = File.ReadAllText(file);
                        using var document = JsonDocument.Parse(text);
                        if (document.RootElement.ValueKind != JsonValueKind.Object ||
                            !document.RootElement.TryGetProperty("Timestamp", out _) ||
                            !document.RootElement.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array ||
                            !document.RootElement.TryGetProperty("ProgramName", out _))
                        { invalid++; continue; }
                        var run = JsonSerializer.Deserialize<RunResult>(text, JsonOptions);
                        if (run is null || run.Items is null || run.Items.Any(i => i is null) || string.IsNullOrWhiteSpace(run.ProgramName)) { invalid++; continue; }
                        records.Add(new RecordRow(file, run));
                    }
                    catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
                    { invalid++; }
                }
                return (records.OrderByDescending(r => r.Run.Timestamp).ToList(), invalid);
            });
            _allRecords = loaded.Item1;
            _invalidCount = loaded.Item2;
            var progs = new[] { "（全部程序）" }.Concat(_allRecords.Select(r => r.ProgramName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)).ToArray();
            _programFilter.ItemsSource = progs;
            _programFilter.SelectedIndex = 0;
            ApplyFilter();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _allRecords = []; _runs.ItemsSource = null; _items.ItemsSource = null;
            _status.Text = "无法读取记录目录：" + ex.Message;
            _detail.Text = "记录目录不可读取"; _path.Text = _directory;
        }
        finally { _refresh.IsEnabled = true; _initialLoad.TrySetResult(true); }
    }

    private void ApplyFilter()
    {
        var prog = _programFilter.SelectedIndex > 0 ? _programFilter.SelectedItem as string : null;
        var verdict = _verdictFilter.SelectedIndex > 0 ? _verdictFilter.SelectedItem as string : null;
        var kw = _keywordBox.Text.Trim();

        IEnumerable<RecordRow> q = _allRecords;
        if (prog is not null) q = q.Where(r => r.ProgramName == prog);
        if (verdict is not null) q = q.Where(r => r.Verdict == verdict);
        if (kw.Length > 0)
            q = q.Where(r => r.LotNumber.Contains(kw, StringComparison.OrdinalIgnoreCase)
                          || r.OperatorName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                          || r.ImageName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                          || r.SerialNumber.Contains(kw, StringComparison.OrdinalIgnoreCase));
        var list = q.ToList();
        _runs.ItemsSource = list;
        _exportSummaryBtn.IsEnabled = list.Count > 0;
        _status.Text = _allRecords.Count == 0
            ? "暂无已保存的测量记录。执行测量后会自动记录。"
            : $"显示 {list.Count} / 共 {_allRecords.Count} 次测量（按时间倒序）。" + (_invalidCount > 0 ? $" 已跳过 {_invalidCount} 个无效文件。" : "");
        if (list.Count > 0) _runs.SelectedIndex = 0;
        else { _items.ItemsSource = null; _detail.Text = "当前筛选条件下没有记录"; _path.Text = ""; _reportBtn.IsEnabled = false; _segmentsBtn.IsEnabled = false; }
    }

    private void ShowSelection()
    {
        if (_runs.SelectedItem is not RecordRow row) { _reportBtn.IsEnabled = false; _segmentsBtn.IsEnabled = false; return; }
        var r = row.Run;
        _detail.Text = $"{row.TimeText}   |   {r.ProgramName}   |   {row.Verdict}   |   {r.ElapsedMilliseconds:0} ms";
        var provTag = r.Provenance is { } p ? $"   |   追溯：{ProvenanceTracker.FormatShortSummary(p)}" : "";
        _path.Text = "待测图像：" + r.ImagePath + "   |   记录文件：" + Path.GetFileName(row.FilePath) + provTag;
        var itemRows = MeasurementCatalog.EnumerateAllItems(r).Select(x => new ItemRow(x.Item, x.WorkpiecePrefix)).ToList();
        _items.ItemsSource = itemRows;
        var hasReportableItems = r.Items.Count > 0 || (r.Workpieces is { Count: > 0 } wps && wps.Any(w => w.Items.Count > 0));
        _reportBtn.IsEnabled = hasReportableItems;
        if (itemRows.Count > 0) _items.SelectedIndex = 0;
        _segmentsBtn.IsEnabled = itemRows.Count > 0;
    }

    private void OpenSelectedReport()
    {
        if (_runs.SelectedItem is not RecordRow row) { _status.Text = "请先选择一条测量记录。"; return; }
        if (row.Run.Items.Count == 0 && (row.Run.Workpieces is null || !row.Run.Workpieces.Any(w => w.Items.Count > 0)))
        {
            _status.Text = "该条记录无有效测量项目，无法生成报告。";
            return;
        }
        LocalSettings? cfg = null;
        try { cfg = LocalSettingsStore.Load(); } catch { }
        var opts = new SingleReportOptions
        {
            Title = "历史测量记录报告",
            CompanyName = cfg?.DefaultCompanyName ?? "",
            LotNumber = row.Run.LotNumber,
            SerialNumber = row.Run.SerialNumber,
            OperatorName = row.Run.OperatorName,
            LengthDecimals = cfg?.LengthDecimals ?? 3
        };
        try { new ReportWindow(row.Run, opts) { Owner = this }.ShowDialog(); }
        catch (Exception ex) { _status.Text = "无法打开报告：" + ex.Message; }
    }

    private void OpenSelectedDetails()
    {
        if (_runs.SelectedItem is not RecordRow row || _items.SelectedItem is not ItemRow item) { _status.Text = "请先选择一条记录和测量项目。"; return; }
        CreateStoredDetails(row.Run, item.Item).ShowDialog();
    }

    private void ExportSummaryClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "导出筛选记录汇总 CSV", Filter = "CSV 文件|*.csv", FileName = "测量记录汇总-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv" };
        if (d.ShowDialog(this) != true) return;
        try { ExportSummaryCsv(d.FileName); _status.Text = "已导出汇总 CSV：" + d.FileName; }
        catch (Exception ex) { _status.Text = "导出汇总失败：" + ex.Message; }
    }

    internal void ExportSummaryCsv(string path)
    {
        static string E(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("时间,测量程序,批号,串行,担当者,件数,整体判定,定位分数,耗时ms,图像,软件版本,SDK版本,程序摘要,公差摘要,标定摘要,追溯ID\r\n");
        foreach (var row in _runs.Items.Cast<RecordRow>())
        {
            var p = row.Run.Provenance;
            var sdk = p is null ? "" : (string.IsNullOrWhiteSpace(p.SdkSourceCommit) ? p.SdkApiVersion : $"{p.SdkApiVersion}@{ProvenanceTracker.Short(p.SdkSourceCommit, 9)}");
            sb.AppendLine(string.Join(",",
                E(row.TimeText), E(row.ProgramName), E(row.Run.LotNumber), E(row.Run.SerialNumber), E(row.Run.OperatorName),
                row.Run.Workpieces.Count > 1 ? row.Run.Workpieces.Count : 1, E(row.Verdict),
                row.Run.Located ? row.Run.LocationScore.ToString("0.####", CultureInfo.InvariantCulture) : "",
                row.Run.ElapsedMilliseconds.ToString("0.0", CultureInfo.InvariantCulture), E(row.Run.ImagePath),
                E(p?.AppVersion ?? ""), E(sdk), E(ProvenanceTracker.Short(p?.ProgramSha256, 16)),
                E(ProvenanceTracker.Short(p?.ToleranceSha256, 16)), E(ProvenanceTracker.Short(p?.CalibrationSha256, 16)), E(p?.RunId ?? "")));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    internal void FilterForVerification(string? verdict = null, string? keyword = null)
    {
        _verdictFilter.SelectedItem = string.IsNullOrEmpty(verdict) ? "全部" : verdict;
        _keywordBox.Text = keyword ?? "";
    }

    private MeasurementDetailsWindow CreateStoredDetails(RunResult run, ItemResult item)
    {
        BitmapSource? image = null;
        try
        {
            if (File.Exists(run.ImagePath))
            {
                using var stream = File.OpenRead(run.ImagePath); var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); image = bitmap;
            }
        }
        catch { }
        return new MeasurementDetailsWindow(item, image) { Owner = this };
    }

    internal MeasurementDetailsWindow CreateStoredDetailsForVerification(string programName, string itemId)
    {
        var row = _runs.Items.Cast<RecordRow>().First(r => r.Run.ProgramName == programName && r.Run.Items.Any(i => i.ItemId == itemId && i.Samples.Count > 0));
        _runs.SelectedItem = row; var item = row.Run.Items.Single(i => i.ItemId == itemId); _items.SelectedItem = _items.Items.Cast<ItemRow>().First(i => i.Item.ItemId == itemId);
        return CreateStoredDetails(row.Run, item);
    }

    private sealed record RecordRow(string FilePath, RunResult Run)
    {
        public string TimeText => Run.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        public string ProgramName => Run.ProgramName;
        public string LotNumber => string.IsNullOrEmpty(Run.LotNumber) ? "—" : Run.LotNumber;
        public string SerialNumber => string.IsNullOrEmpty(Run.SerialNumber) ? "—" : Run.SerialNumber;
        public string OperatorName => string.IsNullOrEmpty(Run.OperatorName) ? "—" : Run.OperatorName;
        public string WorkpieceCountText => Run.Workpieces.Count > 1 ? $"{Run.Workpieces.Count}件" : "1件";
        public string Verdict => Run.Verdict == "OK" && Run.HasWarning ? "警告OK" : Run.Verdict;
        public string ImageName => Path.GetFileName(Run.ImagePath);
        public string ScoreText => Run.Located ? Run.LocationScore.ToString("0.000", CultureInfo.InvariantCulture) : "—";
    }

    private sealed record ItemRow(ItemResult Item, string Prefix = "")
    {
        public string Name => Prefix + Item.Name;
        public string ValueText => Item.Value is double value ? value.ToString("0.###", CultureInfo.InvariantCulture) : Item.IsReference && Item.Verdict == "OK" ? "要素" : "—";
        public string Unit => Item.Unit;
        private bool ReferenceOnly => Item.IsReference || (Item.Message ?? "").Contains("不作实体边长", StringComparison.Ordinal) || (Item.Message ?? "").Contains("不参与尺寸公差", StringComparison.Ordinal);
        public string LowerText => ReferenceOnly || !Item.HasLowerLimit ? "—" : Item.LowerLimit.ToString("0.###", CultureInfo.InvariantCulture);
        public string UpperText => ReferenceOnly || !Item.HasUpperLimit ? "—" : Item.UpperLimit.ToString("0.###", CultureInfo.InvariantCulture);
        public string Verdict => Item.IsWarning ? "警告OK" : Item.Verdict;
        public string Message => Item.Message;
    }
}
