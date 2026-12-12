using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>
/// Repeatability and measurement stability diagnostic window with top-10 bar chart,
/// item summary diagnostics, per-run NG-highlighted result matrix, and CSV report export.
/// </summary>
public sealed class MeasurementDiagnosticWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly Func<string, CancellationToken, Task<RunResult>> _runImageAsync;
    private readonly Func<CancellationToken, Task<(string Path, string Label)>>? _captureLiveFrameAsync;
    private readonly string? _currentImagePath;

    private readonly List<DiagnosticRunSample> _samples = [];
    private List<DiagnosticItemSummary> _allSummaries = [];
    private bool _busy;
    private CancellationTokenSource? _batchCts;

    private readonly ComboBox _metricBox = new() { Width = 148, Height = 26, Margin = new Thickness(0, 0, 8, 0) };
    private readonly ComboBox _sortBox = new() { Width = 84, Height = 26, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Button _addImagesBtn = new() { Content = "添加待测图像诊断…", Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _repeat5Btn = new() { Content = "实时连拍 5 次重复性诊断", Padding = new Thickness(11, 4, 11, 4) };
    private readonly Button _cancelRunBtn = new() { Content = "中止执行", Padding = new Thickness(9, 4, 9, 4), Visibility = Visibility.Collapsed };
    private readonly Button _deleteRowBtn = new() { Content = "删除选中行", Padding = new Thickness(9, 4, 9, 4) };
    private readonly Button _clearAllBtn = new() { Content = "全部删除", Padding = new Thickness(9, 4, 9, 4) };
    private readonly Button _exportCsvBtn = new() { Content = "导出诊断报告 CSV…", Padding = new Thickness(10, 4, 10, 4), IsEnabled = false };

    private readonly DiagnosticBarChart _barChart = new() { Height = 212 };
    private readonly CheckBox _hideOkItemsChk = new() { Content = "不显示 OK 的要素", Margin = new Thickness(0, 0, 18, 0), FontSize = 11.5 };
    private readonly CheckBox _hideOkResultsChk = new() { Content = "不显示 OK 的结果", Margin = new Thickness(0, 0, 18, 0), FontSize = 11.5 };
    private readonly TextBlock _kpiBadgeText = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold };

    private readonly TabControl _bottomTabs = new();
    private readonly DataGrid _summaryGrid = MakeGrid();
    private readonly DataGrid _matrixGrid = MakeGrid();

    private readonly TextBlock _headerSubText = new() { FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(12, 1, 0, 0) };
    private readonly TextBlock _statusText = new() { FontSize = 11, Foreground = Hex("#4B5563") };

    private static SolidColorBrush Hex(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    public MeasurementDiagnosticWindow(
        MeasurementProgram program,
        Func<string, CancellationToken, Task<RunResult>> runImageAsync,
        string? currentImagePath = null,
        RunResult? initialRun = null,
        Func<CancellationToken, Task<(string Path, string Label)>>? captureLiveFrameAsync = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(runImageAsync);

        _program = program;
        _runImageAsync = runImageAsync;
        _captureLiveFrameAsync = captureLiveFrameAsync;
        _currentImagePath = currentImagePath;
        if (_captureLiveFrameAsync is null)
            _repeat5Btn.Content = "算法一致性复测 (5次)…";

        Title = "测量状态诊断 — 重复性与稳定性分析";
        AppTheme.ApplyWorkAreaBounds(this, 1180, 760, 960, 620);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // Top Dark Instrument Header Bar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLeft.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) });
        titleLeft.Children.Add(new TextBlock { Text = "测量状态诊断", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        titleLeft.Children.Add(_headerSubText);
        topBar.Child = titleLeft;
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        // Footer Bar
        var footer = new Border
        {
            Background = Hex("#DFE3E8"),
            BorderBrush = Hex("#A7AFB9"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 7, 12, 7)
        };
        var footDock = new DockPanel();
        var closeBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(16, 5, 16, 5) };
        DockPanel.SetDock(closeBtn, Dock.Right);
        footDock.Children.Add(closeBtn);
        footDock.Children.Add(_statusText);
        footer.Child = footDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Main Body
        var root = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        outer.Children.Add(root);

        // Row 0: Controls & Action Toolbar
        var toolbarCard = new Border
        {
            Background = Hex("#F5F6F8"),
            BorderBrush = Hex("#B4BCC6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var tbWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

        _metricBox.Items.Add("极差 (最大-最小)");
        _metricBox.Items.Add("标准差 (σ)");
        _metricBox.Items.Add("6σ");
        _metricBox.Items.Add("NG 次数");
        _metricBox.SelectedIndex = 0;

        _sortBox.Items.Add("降序");
        _sortBox.Items.Add("升序");
        _sortBox.SelectedIndex = 0;

        if (Application.Current?.TryFindResource("PrimaryButton") is Style primaryStyle)
            _repeat5Btn.Style = primaryStyle;

        tbWrap.Children.Add(new TextBlock { Text = "指标：", FontSize = 11.5, Foreground = Hex("#475569"), Margin = new Thickness(2, 0, 4, 0) });
        tbWrap.Children.Add(_metricBox);
        tbWrap.Children.Add(new TextBlock { Text = "排序：", FontSize = 11.5, Foreground = Hex("#475569"), Margin = new Thickness(0, 0, 4, 0) });
        tbWrap.Children.Add(_sortBox);
        tbWrap.Children.Add(_addImagesBtn);
        tbWrap.Children.Add(_repeat5Btn);
        tbWrap.Children.Add(_cancelRunBtn);
        tbWrap.Children.Add(_deleteRowBtn);
        tbWrap.Children.Add(_clearAllBtn);
        tbWrap.Children.Add(_exportCsvBtn);
        toolbarCard.Child = tbWrap;
        Grid.SetRow(toolbarCard, 0);
        root.Children.Add(toolbarCard);

        // Row 1: Upper Bar Chart Card
        var chartCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#A7AFB9"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 0, 0, 8),
            Child = _barChart
        };
        Grid.SetRow(chartCard, 1);
        root.Children.Add(chartCard);

        // Row 2: Filter & KPI Strip
        var filterBar = new Border
        {
            Background = Hex("#ECEEF2"),
            BorderBrush = Hex("#B8C1CC"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 0, 6)
        };
        var filterDock = new DockPanel();
        DockPanel.SetDock(_kpiBadgeText, Dock.Right);
        filterDock.Children.Add(_kpiBadgeText);
        var filterLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        filterLeft.Children.Add(_hideOkItemsChk);
        filterLeft.Children.Add(_hideOkResultsChk);
        filterDock.Children.Add(filterLeft);
        filterBar.Child = filterDock;
        Grid.SetRow(filterBar, 2);
        root.Children.Add(filterBar);

        // Row 3: Bottom Tabs (Summary & Per-Run Matrix)
        BuildSummaryGridColumns();
        _bottomTabs.Items.Add(new TabItem { Header = "要素稳定性诊断汇总", Content = _summaryGrid });
        _bottomTabs.Items.Add(new TabItem { Header = "逐次测量明细矩阵", Content = _matrixGrid });
        Grid.SetRow(_bottomTabs, 3);
        root.Children.Add(_bottomTabs);

        // Wire Events
        _metricBox.SelectionChanged += (_, _) => RefreshAllViews();
        _sortBox.SelectionChanged += (_, _) => RefreshAllViews();
        _hideOkItemsChk.Checked += (_, _) => RefreshAllViews();
        _hideOkItemsChk.Unchecked += (_, _) => RefreshAllViews();
        _hideOkResultsChk.Checked += (_, _) => RefreshAllViews();
        _hideOkResultsChk.Unchecked += (_, _) => RefreshAllViews();

        _addImagesBtn.Click += async (_, _) => await AddImagesDiagnosticAsync();
        _repeat5Btn.Click += async (_, _) => await RunCurrentImageRepeatAsync(5);
        _cancelRunBtn.Click += (_, _) => _batchCts?.Cancel();
        _deleteRowBtn.Click += (_, _) => DeleteSelectedRun();
        _clearAllBtn.Click += (_, _) => ClearAllSamples();
        _exportCsvBtn.Click += (_, _) => ExportCsvClick();
        Closing += (_, _) => { _closing = true; _batchCts?.Cancel(); };

        if (initialRun is not null)
        {
            var srcLabel = !string.IsNullOrWhiteSpace(initialRun.ImagePath)
                ? Path.GetFileName(initialRun.ImagePath)
                : !string.IsNullOrWhiteSpace(_currentImagePath) ? Path.GetFileName(_currentImagePath) : "初始测量结果";
            _samples.Add(new DiagnosticRunSample(1, srcLabel, initialRun));
        }

        RefreshAllViews();
    }

    private void BuildSummaryGridColumns()
    {
        _summaryGrid.Columns.Add(TextCol("项目名称", nameof(SummaryRow.Name), 118));
        _summaryGrid.Columns.Add(TextCol("单位", nameof(SummaryRow.Unit), 40));
        _summaryGrid.Columns.Add(TextCol("有效/总次", nameof(SummaryRow.ValidRatioText), 62));
        _summaryGrid.Columns.Add(TextCol("NG数", nameof(SummaryRow.NgCount), 42));
        _summaryGrid.Columns.Add(TextCol("均值", nameof(SummaryRow.MeanText), 68));
        _summaryGrid.Columns.Add(TextCol("最小值", nameof(SummaryRow.MinText), 68));
        _summaryGrid.Columns.Add(TextCol("最大值", nameof(SummaryRow.MaxText), 68));
        _summaryGrid.Columns.Add(TextCol("极差", nameof(SummaryRow.RangeText), 64));
        _summaryGrid.Columns.Add(TextCol("标准差 (σ)", nameof(SummaryRow.StdDevText), 70));
        _summaryGrid.Columns.Add(TextCol("6σ", nameof(SummaryRow.SixSigmaText), 64));
        _summaryGrid.Columns.Add(TextCol("平均边缘点", nameof(SummaryRow.AvgEdgeText), 78));
        _summaryGrid.Columns.Add(MakeGradeBadgeColumn());
        var adviceStyle = new Style(typeof(TextBlock));
        adviceStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        adviceStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(SummaryRow.Advice))));
        var adviceCol = TextCol("优化建议", nameof(SummaryRow.Advice), 1, star: true);
        adviceCol.MinWidth = 160;
        adviceCol.ElementStyle = adviceStyle;
        _summaryGrid.Columns.Add(adviceCol);
    }

    private async Task AddImagesDiagnosticAsync()
    {
        if (_busy) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择多张待测图像进行稳定性诊断",
            Filter = "图像文件|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|所有文件|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0)
            return;

        await ExecuteBatchAsync(dlg.FileNames.Select(p => (Path: p, Label: Path.GetFileName(p))).ToList());
    }

    private async Task RunCurrentImageRepeatAsync(int repeatCount)
    {
        if (_busy) return;
        if (_captureLiveFrameAsync is not null)
        {
            SetBusy(true);
            _batchCts?.Dispose();
            _batchCts = new CancellationTokenSource();
            var ct = _batchCts.Token;
            var added = 0;
            var failed = 0;
            var tempPaths = new List<string>();
            try
            {
                for (var i = 1; i <= repeatCount; i++)
                {
                    if (_closing || ct.IsCancellationRequested) break;
                    _statusText.Text = $"正在从相机采集并诊断 ({i}/{repeatCount}) …";
                    try
                    {
                        var (capPath, label) = await _captureLiveFrameAsync(ct);
                        tempPaths.Add(capPath);
                        var result = await _runImageAsync(capPath, ct);
                        _samples.Add(new DiagnosticRunSample(_samples.Count + 1, $"{label} (#{i})", result));
                        added++;
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        failed++;
                        _samples.Add(new DiagnosticRunSample(_samples.Count + 1, $"实时采图 #{i} [异常]", new RunResult
                        {
                            ProgramName = _program.Name,
                            Verdict = "未测出",
                            Message = ex.Message
                        }));
                    }
                }
            }
            finally
            {
                foreach (var p in tempPaths) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
                SetBusy(false);
                if (!_closing)
                {
                    RefreshAllViews();
                    _statusText.Text = ct.IsCancellationRequested
                        ? $"实时连拍诊断已中止：已完成 {added} 次有效运行。"
                        : failed > 0
                            ? $"实时连拍诊断完成：新增 {added} 次有效运行，{failed} 次异常；累计 {_samples.Count} 次。"
                            : $"实时连拍诊断完成：新增 {added} 次实拍样本，累计 {_samples.Count} 次。";
                }
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(_currentImagePath) || !File.Exists(_currentImagePath))
        {
            MessageBox.Show(
                this,
                "当前工作台未连接相机且尚未加载有效图像文件。\n请先连接相机，或点击「添加待测图像诊断…」选择多张不同实拍图像进行重复性评估。",
                "重复性诊断提示",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "当前未连接实时相机。对同一张静态磁盘图像重复运行 5 次仅能验证算法确定性（极差/σ 将为 0，不能代表真实光学或装夹重复性）。\n\n建议优先点击「添加待测图像诊断…」导入多张实拍工件图像。\n\n是否仍对当前静态图像执行 5 次算法一致性复测？",
            "静态图像重复性提示",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (confirm != MessageBoxResult.Yes) return;

        var fileName = Path.GetFileName(_currentImagePath);
        var plan = new List<(string Path, string Label)>(repeatCount);
        for (var i = 1; i <= repeatCount; i++)
            plan.Add((_currentImagePath, $"{fileName} (静态复测#{i})"));

        await ExecuteBatchAsync(plan);
    }

    private bool _closing;

    private async Task ExecuteBatchAsync(List<(string Path, string Label)> batch)
    {
        SetBusy(true);
        _batchCts?.Dispose();
        _batchCts = new CancellationTokenSource();
        var ct = _batchCts.Token;
        var added = 0;
        var failed = 0;
        try
        {
            for (var i = 0; i < batch.Count; i++)
            {
                if (_closing || ct.IsCancellationRequested) break;
                var (path, label) = batch[i];
                _statusText.Text = $"正在执行诊断测量 ({i + 1}/{batch.Count})：{label} …";
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                if (_closing || ct.IsCancellationRequested) break;

                try
                {
                    var result = await _runImageAsync(path, ct);
                    var nextIndex = _samples.Count + 1;
                    _samples.Add(new DiagnosticRunSample(nextIndex, label, result));
                    added++;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failed++;
                    var errResult = new RunResult
                    {
                        ProgramName = _program.Name,
                        ImagePath = path,
                        Verdict = "未测出",
                        Message = ex.Message
                    };
                    var nextIndex = _samples.Count + 1;
                    _samples.Add(new DiagnosticRunSample(nextIndex, label + " [异常]", errResult));
                }
            }
        }
        finally
        {
            SetBusy(false);
            if (!_closing)
            {
                RefreshAllViews();
                _statusText.Text = ct.IsCancellationRequested
                    ? $"诊断执行已中止：已完成 {added} 次运行，当前累计 {_samples.Count} 次样本。"
                    : failed > 0
                        ? $"诊断执行完成：新增 {added} 次有效运行，{failed} 次执行异常；当前累计 {_samples.Count} 次样本。"
                        : $"诊断执行完成：新增 {added} 次测量，当前累计 {_samples.Count} 次诊断样本。";
            }
        }
    }

    private void DeleteSelectedRun()
    {
        if (_busy || _samples.Count == 0) return;

        if (_matrixGrid.SelectedItem is MatrixRow row)
        {
            var target = _samples.FirstOrDefault(s => s.RunIndex == row.RunIndex);
            if (target is not null)
            {
                _samples.Remove(target);
                ReindexSamples();
                RefreshAllViews();
                _statusText.Text = $"已删除第 #{row.RunIndex} 次测量样本，剩余 {_samples.Count} 次。";
                return;
            }
        }

        // If user is on Tab 0 and no matrix row was explicitly picked, switch to Tab 1 or remove last run if confirmed
        if (_bottomTabs.SelectedIndex != 1)
        {
            _bottomTabs.SelectedIndex = 1;
            if (_matrixGrid.Items.Count > 0)
                _matrixGrid.SelectedIndex = _matrixGrid.Items.Count - 1;
            _statusText.Text = "已在「逐次测量明细矩阵」中定位到最近一次运行，再次点击「删除选中行」可移除选中次序。";
        }
    }

    private void ClearAllSamples()
    {
        if (_busy || _samples.Count == 0) return;
        _samples.Clear();
        RefreshAllViews();
        _statusText.Text = "已清空全部诊断样本。";
    }

    private void ExportCsvClick()
    {
        if (_samples.Count == 0 || _allSummaries.Count == 0) return;
        var baseName = string.Concat((_program.Name + "-测量状态诊断报告.csv")
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dlg = new SaveFileDialog
        {
            Title = "导出测量状态诊断报告 CSV",
            Filter = "CSV 文件|*.csv",
            FileName = baseName
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                MeasurementDiagnosticService.ExportCsv(_allSummaries, _samples, dlg.FileName);
                _statusText.Text = "已导出诊断报告：" + dlg.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出失败：" + ex.Message, "诊断导出", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void ReindexSamples()
    {
        for (var i = 0; i < _samples.Count; i++)
            _samples[i] = _samples[i] with { RunIndex = i + 1 };
    }

#if INCLUDE_VERIFICATION
    internal Task RunBatchForVerificationAsync(List<(string Path, string Label)> batch) => ExecuteBatchAsync(batch);
    internal void ExportCsvForVerification(string path) => MeasurementDiagnosticService.ExportCsv(_allSummaries, _samples, path);
    internal int SampleCountForVerification => _samples.Count;
    internal IReadOnlyList<DiagnosticItemSummary> SummariesForVerification => _allSummaries;
#endif

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _addImagesBtn.IsEnabled = !busy;
        _repeat5Btn.IsEnabled = !busy;
        _cancelRunBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _deleteRowBtn.IsEnabled = !busy && _samples.Count > 0;
        _clearAllBtn.IsEnabled = !busy && _samples.Count > 0;
        _exportCsvBtn.IsEnabled = !busy && _samples.Count > 0;
    }

    private void RefreshAllViews()
    {
        _allSummaries = MeasurementDiagnosticService.Analyze(_samples);
        _headerSubText.Text = $"程序：{_program.Name}   |   已诊断样本：{_samples.Count} 次   |   要素数：{_allSummaries.Count} 项";

        var unstableCount = _allSummaries.Count(s => s.StabilityGrade == "不稳定");
        var warnCount = _allSummaries.Count(s => s.StabilityGrade == "注意");
        var goodCount = _allSummaries.Count(s => s.StabilityGrade == "良好");
        var refCount = _allSummaries.Count(s => s.StabilityGrade == "参考");
        var insuffCount = _allSummaries.Count(s => s.StabilityGrade == "样本不足");
        if (_allSummaries.Count == 0)
        {
            _kpiBadgeText.Text = "暂无诊断数据";
        }
        else
        {
            var parts = new List<string> { $"不稳定：{unstableCount}", $"注意：{warnCount}", $"良好：{goodCount}" };
            if (refCount > 0) parts.Add($"参考：{refCount}");
            if (insuffCount > 0) parts.Add($"样本不足：{insuffCount}");
            _kpiBadgeText.Text = string.Join("    ", parts);
        }
        _kpiBadgeText.Foreground = unstableCount > 0 ? Hex("#B91C1C") : warnCount > 0 ? Hex("#B45309") : goodCount > 0 ? Hex("#15803D") : Hex("#475569");

        var metricIdx = _metricBox.SelectedIndex;
        var descending = _sortBox.SelectedIndex == 0;
        var hideOkItems = _hideOkItemsChk.IsChecked == true;
        var hideOkResults = _hideOkResultsChk.IsChecked == true;

        IEnumerable<DiagnosticItemSummary> filtered = _allSummaries;
        if (hideOkItems)
            filtered = filtered.Where(s => (s.StabilityGrade != "良好" && s.StabilityGrade != "参考") || s.NgCount > 0 || s.ValidRuns < s.TotalRuns);

        double MetricVal(DiagnosticItemSummary s) => metricIdx switch
        {
            1 => s.StdDev ?? -1,
            2 => s.SixSigma ?? -1,
            3 => s.NgCount,
            _ => s.Range ?? -1
        };

        var ordered = (descending
            ? filtered.OrderByDescending(MetricVal).ThenByDescending(s => s.NgCount).ThenBy(s => s.Name, StringComparer.Ordinal)
            : filtered.OrderBy(MetricVal).ThenBy(s => s.NgCount).ThenBy(s => s.Name, StringComparer.Ordinal)).ToList();

        // Update Summary Grid
        _summaryGrid.ItemsSource = ordered.Select(s => new SummaryRow(s)).ToList();

        // Update Top-10 Bar Chart
        var metricLabel = _metricBox.SelectedItem as string ?? "极差 (最大-最小)";
        var chartEntries = ordered.Take(10)
            .Select(s => new ChartBarEntry(
                s.Name,
                Math.Max(0, MetricVal(s) < 0 ? 0 : MetricVal(s)),
                MetricVal(s) >= 0,
                s.Unit,
                s.StabilityGrade,
                s.ValidRuns,
                s.TotalRuns,
                s.NgCount,
                s.Advice))
            .ToList();
        _barChart.SetData(chartEntries, metricLabel);

        // Update Per-Run Detail Matrix
        RebuildMatrixGrid(ordered, hideOkResults);

        _deleteRowBtn.IsEnabled = !_busy && _samples.Count > 0;
        _clearAllBtn.IsEnabled = !_busy && _samples.Count > 0;
        _exportCsvBtn.IsEnabled = !_busy && _samples.Count > 0 && _allSummaries.Count > 0;

        if (_samples.Count == 0)
            _statusText.Text = "请点击「添加待测图像诊断…」或「用当前图执行 5 次重复性诊断」开始分析测量稳定性。";
    }

    private void RebuildMatrixGrid(List<DiagnosticItemSummary> visibleItems, bool hideOkResults)
    {
        _matrixGrid.Columns.Clear();
        _matrixGrid.Columns.Add(TextCol("次序", nameof(MatrixRow.RunIndexText), 52));
        _matrixGrid.Columns.Add(TextCol("图像来源", nameof(MatrixRow.SourceName), 160));
        _matrixGrid.Columns.Add(MakeVerdictColumn());
        _matrixGrid.Columns.Add(TextCol("耗时(ms)", nameof(MatrixRow.ElapsedText), 72));

        for (var colIdx = 0; colIdx < visibleItems.Count; colIdx++)
        {
            var item = visibleItems[colIdx];
            var hdr = string.IsNullOrEmpty(item.Unit) ? item.Name : $"{item.Name} ({item.Unit})";
            _matrixGrid.Columns.Add(MakeMatrixCellColumn(hdr, colIdx));
        }

        var rows = new List<MatrixRow>(_samples.Count);
        foreach (var sample in _samples)
        {
            var overall = sample.Result?.Verdict ?? "未测出";
            var anyAbnormal = !string.Equals(overall, "OK", StringComparison.OrdinalIgnoreCase);

            var cells = new List<MatrixCell>(visibleItems.Count);
            foreach (var item in visibleItems)
            {
                var hit = sample.Result?.Items.FirstOrDefault(i => string.Equals(i.ItemId, item.ItemId, StringComparison.Ordinal));
                var cell = MatrixCell.FromResult(hit);
                if (cell.IsAbnormal) anyAbnormal = true;
                cells.Add(cell);
            }

            if (hideOkResults && !anyAbnormal)
                continue;

            rows.Add(new MatrixRow(
                sample.RunIndex,
                sample.SourceName,
                overall,
                (sample.Result?.ElapsedMilliseconds ?? 0).ToString("0.0", CultureInfo.InvariantCulture),
                cells));
        }

        _matrixGrid.ItemsSource = rows;
    }

    private static DataGrid MakeGrid() => new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        RowHeaderWidth = 0,
        RowHeight = 26,
        ColumnHeaderHeight = 27,
        Background = Brushes.White,
        BorderThickness = new Thickness(0)
    };

    private static DataGridTextColumn TextCol(string header, string bindingPath, double width, bool star = false) => new()
    {
        Header = header,
        Binding = new Binding(bindingPath),
        Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width)
    };

    private static DataGridTemplateColumn MakeGradeBadgeColumn()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetBinding(Border.BackgroundProperty, new Binding(nameof(SummaryRow.GradeBg)));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(7, 1, 7, 1));
        borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        borderFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var textFactory = new FrameworkElementFactory(typeof(TextBlock));
        textFactory.SetBinding(TextBlock.TextProperty, new Binding(nameof(SummaryRow.StabilityGrade)));
        textFactory.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(SummaryRow.GradeFg)));
        textFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        textFactory.SetValue(TextBlock.FontSizeProperty, 11.0);
        borderFactory.AppendChild(textFactory);

        return new DataGridTemplateColumn
        {
            Header = "稳定性等级",
            Width = 82,
            CellTemplate = new DataTemplate { VisualTree = borderFactory }
        };
    }

    private static DataGridTemplateColumn MakeVerdictColumn()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetBinding(Border.BackgroundProperty, new Binding(nameof(MatrixRow.VerdictBg)));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
        borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);

        var textFactory = new FrameworkElementFactory(typeof(TextBlock));
        textFactory.SetBinding(TextBlock.TextProperty, new Binding(nameof(MatrixRow.OverallVerdict)));
        textFactory.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(MatrixRow.VerdictFg)));
        textFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        textFactory.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        borderFactory.AppendChild(textFactory);

        return new DataGridTemplateColumn
        {
            Header = "整体判定",
            Width = 72,
            CellTemplate = new DataTemplate { VisualTree = borderFactory }
        };
    }

    private static DataGridTemplateColumn MakeMatrixCellColumn(string header, int colIndex)
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetBinding(Border.BackgroundProperty, new Binding($"Cells[{colIndex}].Bg"));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
        borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);

        var textFactory = new FrameworkElementFactory(typeof(TextBlock));
        textFactory.SetBinding(TextBlock.TextProperty, new Binding($"Cells[{colIndex}].DisplayText"));
        textFactory.SetBinding(TextBlock.ForegroundProperty, new Binding($"Cells[{colIndex}].Fg"));
        textFactory.SetBinding(TextBlock.FontWeightProperty, new Binding($"Cells[{colIndex}].Weight"));
        textFactory.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        textFactory.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas, Microsoft YaHei UI"));
        borderFactory.AppendChild(textFactory);

        return new DataGridTemplateColumn
        {
            Header = header,
            Width = 104,
            CellTemplate = new DataTemplate { VisualTree = borderFactory }
        };
    }

    private sealed class SummaryRow
    {
        private readonly DiagnosticItemSummary _s;
        public SummaryRow(DiagnosticItemSummary s) => _s = s;
        public string Name => _s.Name;
        public string Unit => _s.Unit;
        public string ValidRatioText => $"{_s.ValidRuns}/{_s.TotalRuns}";
        public int NgCount => _s.NgCount;
        public string MeanText => F(_s.Mean);
        public string MinText => F(_s.Min);
        public string MaxText => F(_s.Max);
        public string RangeText => F(_s.Range);
        public string StdDevText => F(_s.StdDev);
        public string SixSigmaText => F(_s.SixSigma);
        public string AvgEdgeText => _s.AvgEdgeCount.ToString("0.0", CultureInfo.InvariantCulture);
        public string StabilityGrade => _s.StabilityGrade;
        public string Advice => _s.Advice;
        public Brush GradeBg => _s.StabilityGrade switch
        {
            "不稳定" => Hex("#FEE2E2"),
            "注意" => Hex("#FEF3C7"),
            "良好" => Hex("#DCFCE7"),
            _ => Hex("#E2E8F0")
        };
        public Brush GradeFg => _s.StabilityGrade switch
        {
            "不稳定" => Hex("#B91C1C"),
            "注意" => Hex("#B45309"),
            "良好" => Hex("#15803D"),
            _ => Hex("#475569")
        };
        private static string F(double? v) => v is double d && double.IsFinite(d)
            ? d.ToString("0.####", CultureInfo.InvariantCulture) : "—";
    }

    private sealed class MatrixCell
    {
        public string DisplayText { get; init; } = "—";
        public Brush Bg { get; init; } = Brushes.Transparent;
        public Brush Fg { get; init; } = Hex("#1F2937");
        public FontWeight Weight { get; init; } = FontWeights.Normal;
        public bool IsAbnormal { get; init; }

        public static MatrixCell FromResult(ItemResult? hit)
        {
            if (hit is null || string.Equals(hit.Verdict, "未测出", StringComparison.Ordinal) || hit.Value is not double val || !double.IsFinite(val))
            {
                return new MatrixCell
                {
                    DisplayText = "未测出",
                    Bg = Hex("#FEF3C7"),
                    Fg = Hex("#B45309"),
                    Weight = FontWeights.SemiBold,
                    IsAbnormal = true
                };
            }

            var valText = val.ToString("0.####", CultureInfo.InvariantCulture);
            if (string.Equals(hit.Verdict, "NG", StringComparison.OrdinalIgnoreCase))
            {
                return new MatrixCell
                {
                    DisplayText = valText + " NG",
                    Bg = Hex("#FEE2E2"),
                    Fg = Hex("#B91C1C"),
                    Weight = FontWeights.Bold,
                    IsAbnormal = true
                };
            }

            return new MatrixCell
            {
                DisplayText = valText,
                Bg = Brushes.Transparent,
                Fg = Hex("#1F2937"),
                Weight = FontWeights.Normal,
                IsAbnormal = false
            };
        }
    }

    private sealed class MatrixRow
    {
        public int RunIndex { get; }
        public string RunIndexText => $"#{RunIndex}";
        public string SourceName { get; }
        public string OverallVerdict { get; }
        public string ElapsedText { get; }
        public List<MatrixCell> Cells { get; }

        public Brush VerdictBg => OverallVerdict switch
        {
            "OK" => Hex("#DCFCE7"),
            "NG" => Hex("#FEE2E2"),
            _ => Hex("#FEF3C7")
        };
        public Brush VerdictFg => OverallVerdict switch
        {
            "OK" => Hex("#15803D"),
            "NG" => Hex("#B91C1C"),
            _ => Hex("#B45309")
        };

        public MatrixRow(int runIndex, string sourceName, string overallVerdict, string elapsedText, List<MatrixCell> cells)
        {
            RunIndex = runIndex;
            SourceName = sourceName;
            OverallVerdict = overallVerdict;
            ElapsedText = elapsedText;
            Cells = cells;
        }
    }
}

internal sealed record ChartBarEntry(
    string Name,
    double Value,
    bool HasValue,
    string Unit,
    string Grade,
    int ValidRuns,
    int TotalRuns,
    int NgCount,
    string Advice);

internal sealed class DiagnosticBarChart : FrameworkElement
{
    private IReadOnlyList<ChartBarEntry> _entries = [];
    private string _metricTitle = "极差 (最大-最小)";
    private Point? _hover;

    private static SolidColorBrush B(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    public DiagnosticBarChart()
    {
        MouseMove += (_, e) => { _hover = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _hover = null; InvalidateVisual(); };
    }

    public void SetData(IReadOnlyList<ChartBarEntry> entries, string metricTitle)
    {
        _entries = entries;
        _metricTitle = metricTitle;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var aw = ActualWidth;
        var ah = ActualHeight;
        if (aw < 40 || ah < 40) return;

        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, aw, ah));

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        DrawText(dc, $"Top 10 诊断对比柱状图 · 指标：{_metricTitle}", 14, 7, B("#1F2937"), 12, FontWeights.SemiBold, dpi);

        // Legend top-right
        DrawLegend(dc, aw - 220, 8, dpi);

        var left = 64.0;
        var top = 32.0;
        var right = 18.0;
        var bottom = 36.0;
        var plotW = Math.Max(20, aw - left - right);
        var plotH = Math.Max(20, ah - top - bottom);

        dc.DrawRectangle(B("#FAFCFF"), new Pen(B("#D5DCE5"), 1), new Rect(left, top, plotW, plotH));

        if (_entries.Count == 0)
        {
            DrawText(dc, "暂无符合条件的诊断要素数据，请添加图像或执行重复性诊断。", left + 16, top + plotH * 0.42, B("#64748B"), 12, FontWeights.Normal, dpi);
            return;
        }

        var maxVal = _entries.Max(e => e.Value);
        if (maxVal <= 1e-12) maxVal = 1.0;
        var yMax = maxVal * 1.15;

        static string FmtAxis(double val)
        {
            var av = Math.Abs(val);
            if (av == 0) return "0";
            if (av < 0.0005) return val.ToString("0.#####", CultureInfo.InvariantCulture);
            if (av < 0.01) return val.ToString("0.####", CultureInfo.InvariantCulture);
            return val.ToString("0.###", CultureInfo.InvariantCulture);
        }

        var gridPen = new Pen(B("#E5EBF2"), 1);
        for (var g = 0; g <= 4; g++)
        {
            var v = yMax * g / 4.0;
            var y = top + plotH - plotH * g / 4.0;
            dc.DrawLine(gridPen, new Point(left, y), new Point(left + plotW, y));
            DrawText(dc, FmtAxis(v), 6, y - 7, B("#64748B"), 10, FontWeights.Normal, dpi);
        }

        var axisPen = new Pen(B("#475569"), 1.2);
        dc.DrawLine(axisPen, new Point(left, top), new Point(left, top + plotH));
        dc.DrawLine(axisPen, new Point(left, top + plotH), new Point(left + plotW, top + plotH));

        var slotW = plotW / _entries.Count;
        var barW = Math.Clamp(slotW * 0.56, 14, 58);
        var hoveredIdx = -1;

        for (var i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            var barH = e.HasValue ? Math.Max(2, plotH * (e.Value / yMax)) : 2;
            var x = left + i * slotW + (slotW - barW) * 0.5;
            var y = top + plotH - barH;
            var rect = new Rect(x, y, barW, barH);

            if (_hover is Point hp && hp.X >= left + i * slotW && hp.X <= left + (i + 1) * slotW && hp.Y >= top && hp.Y <= top + plotH + 20)
                hoveredIdx = i;

            var fill = e.Grade switch
            {
                "不稳定" => i == hoveredIdx ? B("#B91C1C") : B("#DC2626"),
                "注意" => i == hoveredIdx ? B("#B45309") : B("#D97706"),
                "良好" => i == hoveredIdx ? B("#15803D") : B("#16A34A"),
                _ => i == hoveredIdx ? B("#475569") : B("#94A3B8")
            };
            var borderPen = new Pen(i == hoveredIdx ? B("#1E293B") : fill, i == hoveredIdx ? 1.5 : 0.8);
            dc.DrawRectangle(fill, borderPen, rect);

            var valLabel = e.HasValue ? FmtAxis(e.Value) : "—";
            var valFt = new FormattedText(valLabel, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Consolas"), 10, B("#1F2937"), dpi);
            dc.DrawText(valFt, new Point(x + (barW - valFt.Width) * 0.5, Math.Max(top + 2, y - 14)));

            var shortName = e.Name.Length > 9 ? e.Name[..8] + "…" : e.Name;
            var nameFt = new FormattedText(shortName, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 10, B("#334155"), dpi);
            dc.DrawText(nameFt, new Point(x + (barW - nameFt.Width) * 0.5, top + plotH + 6));
        }

        if (hoveredIdx >= 0 && _hover is Point hpt)
        {
            var he = _entries[hoveredIdx];
            var valTxt = he.HasValue ? $"{he.Value.ToString("0.####", CultureInfo.InvariantCulture)} {he.Unit}".Trim() : "未测出";
            var tip = $"{he.Name} [{he.Grade}]\n{_metricTitle}：{valTxt}\n有效：{he.ValidRuns}/{he.TotalRuns} · NG：{he.NgCount}\n建议：{he.Advice}";
            var ft = new FormattedText(tip, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 10.5, Brushes.White, dpi) { MaxTextWidth = 310 };
            var tw = ft.Width + 14;
            var th = ft.Height + 10;
            var tx = hpt.X + 14 + tw > aw - 8 ? Math.Max(8, hpt.X - tw - 12) : hpt.X + 14;
            var ty = Math.Clamp(hpt.Y - th * 0.5, 6, Math.Max(6, ah - th - 6));
            dc.DrawRoundedRectangle(B("#E81E242C"), new Pen(B("#EA8322"), 1), new Rect(tx, ty, tw, th), 3, 3);
            dc.DrawText(ft, new Point(tx + 7, ty + 5));
        }
    }

    private static void DrawLegend(DrawingContext dc, double x, double y, double dpi)
    {
        var items = new[] { ("#DC2626", "不稳定"), ("#D97706", "注意"), ("#16A34A", "良好") };
        var cx = x;
        foreach (var (hex, lbl) in items)
        {
            dc.DrawRectangle(B(hex), null, new Rect(cx, y + 3, 10, 10));
            var ft = new FormattedText(lbl, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 10.5, B("#475569"), dpi);
            dc.DrawText(ft, new Point(cx + 14, y + 1));
            cx += 66;
        }
    }

    private static void DrawText(DrawingContext dc, string text, double x, double y, Brush brush, double size, FontWeight weight, double dpi)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, dpi);
        dc.DrawText(ft, new Point(x, y));
    }
}
