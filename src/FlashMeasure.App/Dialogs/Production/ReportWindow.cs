using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using FlashMeasure.Core;
using FlashMeasure.Core.Localization;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Read-only measurement report preview with custom fields, embedded program QR code, HTML, Excel, Q-DAS, XPS export, and native Print/PDF.</summary>
public sealed class ReportWindow : Window
{
    private readonly RunResult _result;
    private readonly SingleReportOptions _options;
    private readonly TextBox _titleBox = new() { Height = 24, Padding = new Thickness(4, 1, 4, 1) };
    private readonly TextBox _companyBox = new() { Height = 24, Padding = new Thickness(4, 1, 4, 1) };
    private readonly TextBox _lotBox = new() { Height = 24, Padding = new Thickness(4, 1, 4, 1) };
    private readonly TextBox _serialBox = new() { Height = 24, Padding = new Thickness(4, 1, 4, 1) };
    private readonly TextBox _operatorBox = new() { Height = 24, Padding = new Thickness(4, 1, 4, 1) };
    private readonly TextBox _remarksBox = new() { Height = 24, Padding = new Thickness(4, 1, 4, 1) };
    private readonly CheckBox _includeImgBox = new() { Content = "包含工件图像", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _annotatedImgBox = new() { Content = "叠加实测标注", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _includeQrBox = new() { Content = "包含程序二维码", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _showNomBox = new() { Content = "设计值列", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _showLimBox = new() { Content = "上下限列", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _showMethodBox = new() { Content = "评定方法列", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _visibleOnlyBox = new() { Content = "仅输出可见项", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
    private readonly DataGrid _table = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, RowHeaderWidth = 0, RowHeight = 25, ColumnHeaderHeight = 26 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Hex("#525C68"), FontSize = 11 };
    private readonly Border _imageRegion = new() { Background = Hex("#0D1014"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8) };
    private readonly Border _qrBadgeBorder = new() { Background = Brushes.White, BorderBrush = Hex("#64748B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private BitmapImage? _rawBitmap;
    private BitmapSource? _annotatedBitmap;
    private byte[]? _annotatedPng;
    private BitmapSource? _qrBitmap;

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public ReportWindow(RunResult result, SingleReportOptions? options = null, MeasurementProgram? program = null)
    {
        if (result.Items is null || result.Items.Count == 0) throw new InvalidOperationException("尚无测量结果，请先执行测量。");
        _result = JsonSerializer.Deserialize<RunResult>(JsonSerializer.Serialize(result))!;
        _options = options ?? new() { Language = UiStrings.CurrentLanguage };
        if (string.IsNullOrWhiteSpace(_options.Language)) _options.Language = UiStrings.CurrentLanguage;
        if (options is null) _options.Title = LocalizationManager.T("report.title.default", _options.Language);
        if (string.IsNullOrWhiteSpace(_options.LotNumber)) _options.LotNumber = _result.LotNumber;
        if (string.IsNullOrWhiteSpace(_options.SerialNumber)) _options.SerialNumber = _result.SerialNumber;
        if (string.IsNullOrWhiteSpace(_options.OperatorName)) _options.OperatorName = _result.OperatorName;
        if (string.IsNullOrWhiteSpace(_options.ProgramPath) && program is not null && !string.IsNullOrWhiteSpace(program.FilePath))
            _options.ProgramPath = program.FilePath;

        var isDefaultZhUi = LocalizationManager.IsDefaultLanguage &&
                            string.Equals(_options.Language, LocalizationManager.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase);
        _includeQrBox.Content = isDefaultZhUi ? "包含程序二维码" : "Program QR Code";

        var qrPayload = QrCodeHelper.BuildProgramPayload(_result.ProgramName, _options.ProgramPath);
        _qrBitmap = BuildQrBitmap(qrPayload);

        if (AnnotatedReportRenderer.TryRender(_result, program, _options.LengthDecimals, out var annBmp, out var annPng))
        {
            _annotatedBitmap = annBmp;
            _annotatedPng = annPng;
            if (_options.UseAnnotatedImage && _options.AnnotatedImagePng is null)
                _options.AnnotatedImagePng = annPng;
        }
        if (_options.PolarChartPng is null)
        {
            var polarTarget = MeasurementCatalog.EnumerateAllItems(_result)
                .Select(x => x.Item)
                .FirstOrDefault(i => i.Kind == MeasurementKind.Circularity && i.Verdict != "未测出" && i.EdgePoints.Count >= 6);
            if (polarTarget is not null && Controls.RoundnessPolarChart.RenderToPng(polarTarget) is { Length: > 0 } polarPng)
            {
                _options.PolarChartPng = polarPng;
                _options.PolarChartCaption = LocalizationManager.FFor(_options.Language, "report.caption.polar_item", polarTarget.Name);
            }
        }

        Title = "测量报告预览与输出";
        AppTheme.ApplyWorkAreaBounds(this, 1200, 830, 980, 660);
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
        if (_qrBitmap is not null)
        {
            var qrImg = new Image { Source = _qrBitmap, Width = 38, Height = 38, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(qrImg, BitmapScalingMode.NearestNeighbor);
            _qrBadgeBorder.Child = qrImg;
            _qrBadgeBorder.ToolTip = isDefaultZhUi ? $"程序二维码：{qrPayload}" : $"Program QR: {qrPayload}";
            DockPanel.SetDock(_qrBadgeBorder, Dock.Right);
            topDock.Children.Add(_qrBadgeBorder);
        }

        var overallLabel = _result.Verdict == "OK" && _result.HasWarning ? "警告OK" : _result.Verdict;
        var verdictColor = overallLabel == "OK" ? Hex("#00E65B") : overallLabel == "警告OK" ? Hex("#FFD600") : overallLabel == "NG" ? Hex("#FF4747") : Hex("#F5A623");
        var badge = new Border { Background = Hex("#0E1115"), BorderBrush = verdictColor, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.Child = new TextBlock { Text = overallLabel, Foreground = verdictColor, FontSize = 15, FontWeight = FontWeights.Bold };
        DockPanel.SetDock(badge, Dock.Right); topDock.Children.Add(badge);

        var printBtn = new Button { Content = "打印 / PDF…", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(5, 0, 0, 0) };
        printBtn.Click += PrintClick; DockPanel.SetDock(printBtn, Dock.Right); topDock.Children.Add(printBtn);

        var qdasBtn = new Button { Content = "Q-DAS (.dfq)…", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(5, 0, 0, 0) };
        qdasBtn.Click += SaveQdasClick; DockPanel.SetDock(qdasBtn, Dock.Right); topDock.Children.Add(qdasBtn);

        var tplBtn = new Button { Content = "Excel模板填表…", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(5, 0, 0, 0), ToolTip = "选择工厂自定义 .xlsx 模板并自动填入实测数据" };
        tplBtn.Click += FillExcelTemplateClick; DockPanel.SetDock(tplBtn, Dock.Right); topDock.Children.Add(tplBtn);

        var xlsxBtn = new Button { Content = "Excel (.xlsx)…", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(5, 0, 0, 0) };
        xlsxBtn.Click += SaveXlsxClick; DockPanel.SetDock(xlsxBtn, Dock.Right); topDock.Children.Add(xlsxBtn);

        var xpsBtn = new Button { Content = "XPS…", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(5, 0, 0, 0) };
        xpsBtn.Click += SaveXpsClick; DockPanel.SetDock(xpsBtn, Dock.Right); topDock.Children.Add(xpsBtn);

        var save = new Button { Content = "HTML…", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(12, 5, 12, 5) };
        save.Click += SaveHtmlClick; DockPanel.SetDock(save, Dock.Right); topDock.Children.Add(save);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) });
        titleRow.Children.Add(new TextBlock { Text = _options.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        titleStack.Children.Add(titleRow);
        titleStack.Children.Add(new TextBlock { Text = $"{_result.Timestamp.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}  |  {_result.ProgramName}  |  {_result.ImagePath}", Foreground = Hex("#A4AEBC"), FontSize = 11, Margin = new Thickness(13, 2, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        topDock.Children.Add(titleStack);
        topBar.Child = topDock;
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var root = new Grid { Margin = new Thickness(10, 8, 10, 8) }; outer.Children.Add(root);
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(200) });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });

        // Report Header Field Customization Bar
        var metaGroup = new GroupBox { Header = "报告抬头与附加字段设定（导出 HTML / XPS / 打印时生效）", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8, 5, 8, 6) };
        var metaGrid = new Grid();
        for (var i = 0; i < 6; i++) metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddMetaField(metaGrid, 0, 0, "报告标题", _titleBox, 2);
        AddMetaField(metaGrid, 0, 2, "公司 / 部门抬头", _companyBox, 2);
        AddMetaField(metaGrid, 0, 4, "批号", _lotBox, 1);
        AddMetaField(metaGrid, 0, 5, "串行计数", _serialBox, 1);
        AddMetaField(metaGrid, 1, 0, "担当者", _operatorBox, 1);
        AddMetaField(metaGrid, 1, 1, "检验备注", _remarksBox, 5);
        var fieldRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        fieldRow.Children.Add(new TextBlock { Text = "报告显示字段：", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 0, 6, 0) });
        fieldRow.Children.Add(_includeImgBox);
        fieldRow.Children.Add(_annotatedImgBox);
        fieldRow.Children.Add(_includeQrBox);
        fieldRow.Children.Add(_showNomBox);
        fieldRow.Children.Add(_showLimBox);
        fieldRow.Children.Add(_showMethodBox);
        fieldRow.Children.Add(_visibleOnlyBox);
        Grid.SetRow(fieldRow, 2); Grid.SetColumn(fieldRow, 0); Grid.SetColumnSpan(fieldRow, 6); metaGrid.Children.Add(fieldRow);
        metaGroup.Content = metaGrid;
        root.Children.Add(metaGroup);

        _titleBox.Text = _options.Title;
        _companyBox.Text = _options.CompanyName;
        _lotBox.Text = _options.LotNumber;
        _serialBox.Text = _options.SerialNumber;
        _operatorBox.Text = _options.OperatorName;
        _remarksBox.Text = _options.Remarks;
        _includeImgBox.IsChecked = _options.IncludeImage;
        _annotatedImgBox.IsChecked = _options.UseAnnotatedImage;
        _includeQrBox.IsChecked = _options.IncludeProgramQrCode;
        _showNomBox.IsChecked = _options.ShowNominal;
        _showLimBox.IsChecked = _options.ShowLimits;
        _showMethodBox.IsChecked = _options.ShowMethod;
        _visibleOnlyBox.IsChecked = _options.VisibleOnly;
        _includeImgBox.Checked += (_, _) => { _annotatedImgBox.IsEnabled = true; RefreshImagePreview(); };
        _includeImgBox.Unchecked += (_, _) => { _annotatedImgBox.IsEnabled = false; RefreshImagePreview(); };
        _annotatedImgBox.Checked += (_, _) => RefreshImagePreview();
        _annotatedImgBox.Unchecked += (_, _) => RefreshImagePreview();
        _includeQrBox.Checked += (_, _) => UpdateQrBadgeVisibility();
        _includeQrBox.Unchecked += (_, _) => UpdateQrBadgeVisibility();
        _annotatedImgBox.IsEnabled = _includeImgBox.IsChecked == true;
        UpdateQrBadgeVisibility();
        foreach (var cb in new[] { _showNomBox, _showLimBox, _showMethodBox, _visibleOnlyBox })
        {
            cb.Checked += (_, _) => RefreshTableColumns();
            cb.Unchecked += (_, _) => RefreshTableColumns();
        }

        Grid.SetRow(_imageRegion, 1); root.Children.Add(_imageRegion);
        RefreshImagePreview();

        Column(_table, "测量项目", "Name", 190); Column(_table, "测量值", "ValueText", 105); Column(_table, "单位", "Unit", 55); Column(_table, "设计值", "NominalText", 95); Column(_table, "下限", "LowerText", 95); Column(_table, "上限", "UpperText", 95); Column(_table, "判定", "Verdict", 78); Column(_table, "评定方法与说明", "Message", 1, true, withTooltip: true);
        _table.RowStyle = BuildReportRowStyle();
        RefreshTableColumns();
        Grid.SetRow(_table, 2); root.Children.Add(_table);

        var footerBar = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 5, 8, 5), Margin = new Thickness(0, 8, 0, 0) };
        var footerDock = new DockPanel();
        var closeBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 4, 14, 4) };
        DockPanel.SetDock(closeBtn, Dock.Right); footerDock.Children.Add(closeBtn);
        var sampleTplBtn = new Button { Content = "导出示例 Excel 模板…", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), FontSize = 11 };
        sampleTplBtn.Click += ExportSampleTemplateClick;
        DockPanel.SetDock(sampleTplBtn, Dock.Right); footerDock.Children.Add(sampleTplBtn);
        var footerStack = new StackPanel();
        footerStack.Children.Add(new TextBlock { Text = "支持导出 HTML、Excel (.xlsx)、客户 Excel 模板自动填表、Q-DAS (.dfq)、XPS 及打印/PDF。只读预览，不重新采图。", Foreground = Hex("#525C68"), FontSize = 10.5 });
        footerStack.Children.Add(_status);
        footerDock.Children.Add(footerStack);
        footerBar.Child = footerDock;
        Grid.SetRow(footerBar, 3); root.Children.Add(footerBar);
        _status.Text = "就绪：可编辑上方抬头字段后保存 HTML / XPS 或直接打印。";
    }

    private static BitmapSource? BuildQrBitmap(string payload)
    {
        try
        {
            var bmpBytes = QrCodeHelper.RenderBmp(payload, 148);
            using var ms = new MemoryStream(bmpBytes);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    private void UpdateQrBadgeVisibility()
    {
        _qrBadgeBorder.Visibility = _includeQrBox.IsChecked == true && _qrBitmap is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static void AddMetaField(Grid grid, int row, int col, string label, Control ctrl, int colSpan)
    {
        var p = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 6, row == 0 ? 0 : 4, 0, 0) };
        p.Children.Add(new TextBlock { Text = label, FontSize = 10, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 0, 0, 1) });
        p.Children.Add(ctrl);
        Grid.SetRow(p, row); Grid.SetColumn(p, col); Grid.SetColumnSpan(p, colSpan);
        grid.Children.Add(p);
    }

    private IEnumerable<Row> BuildRows()
    {
        if (_result.Workpieces.Count > 1)
        {
            foreach (var wp in _result.Workpieces)
            {
                var wpTag = string.IsNullOrWhiteSpace(wp.ProgramName) ? $"[#{wp.Index}] " : $"[#{wp.Index} {wp.ProgramName}] ";
                foreach (var i in wp.Items)
                    yield return new Row(i, wpTag, _options.LengthDecimals);
            }
        }
        else
        {
            foreach (var i in _result.Items) yield return new Row(i, "", _options.LengthDecimals);
        }
    }

    private BitmapSource? ActiveReportBitmap()
    {
        if (_includeImgBox.IsChecked != true) return null;
        if (_annotatedImgBox.IsChecked == true && _annotatedBitmap is not null) return _annotatedBitmap;
        if (_rawBitmap is not null) return _rawBitmap;
        var imagePath = _options.ImagePath ?? _result.ImagePath;
        if (!string.IsNullOrWhiteSpace(imagePath) && Path.IsPathFullyQualified(imagePath) && !imagePath.StartsWith("\\\\", StringComparison.Ordinal) && File.Exists(imagePath))
        {
            try
            {
                var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.UriSource = new Uri(imagePath); bitmap.EndInit(); bitmap.Freeze();
                _rawBitmap = bitmap;
                return _rawBitmap;
            }
            catch { return null; }
        }
        return null;
    }

    private static byte[]? EncodeBitmapToPng(BitmapSource? bmp)
    {
        if (bmp is null) return null;
        try
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    private void RefreshImagePreview()
    {
        try
        {
            if (_includeImgBox.IsChecked != true) { _imageRegion.Child = new TextBlock { Text = "此报告未选入图像", Foreground = Hex("#9BA6B4"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; return; }
            var bmp = ActiveReportBitmap();
            if (bmp is null)
            { _imageRegion.Child = new TextBlock { Text = "图像文件不可用；下方保留已完成测量的真实结果。", Foreground = Hex("#9BA6B4"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; return; }
            _imageRegion.Child = new Image { Source = bmp, Stretch = Stretch.Uniform };
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        { _imageRegion.Child = new TextBlock { Text = "无法预览该图像；数值结果不受影响。", Foreground = Hex("#9BA6B4"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; }
    }

    private void RefreshTableColumns()
    {
        if (_table.Columns.Count >= 8)
        {
            _table.Columns[3].Visibility = _showNomBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            _table.Columns[4].Visibility = _showLimBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            _table.Columns[5].Visibility = _showLimBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            _table.Columns[7].Visibility = _showMethodBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        var visOnly = _visibleOnlyBox.IsChecked == true;
        _table.ItemsSource = BuildRows().Where(r => !visOnly || r.IsVisibleItem).ToArray();
    }

    private SingleReportOptions CurrentOptions()
    {
        var lang = string.IsNullOrWhiteSpace(_options.Language) ? UiStrings.CurrentLanguage : _options.Language;
        if (!LocalizationManager.IsDefaultLanguage && string.Equals(lang, LocalizationManager.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase))
            lang = UiStrings.CurrentLanguage;
        _options.Language = lang;
        _options.Title = string.IsNullOrWhiteSpace(_titleBox.Text) ? LocalizationManager.T("report.title.default", lang) : _titleBox.Text.Trim();
        _options.CompanyName = _companyBox.Text.Trim();
        _options.LotNumber = _lotBox.Text.Trim();
        _options.SerialNumber = _serialBox.Text.Trim();
        _options.OperatorName = _operatorBox.Text.Trim();
        _options.Remarks = _remarksBox.Text.Trim();
        _options.IncludeImage = _includeImgBox.IsChecked == true;
        _options.UseAnnotatedImage = _annotatedImgBox.IsChecked == true;
        _options.IncludeProgramQrCode = _includeQrBox.IsChecked == true;
        if (_options.IncludeImage)
        {
            if (_options.UseAnnotatedImage)
                _options.AnnotatedImagePng = _annotatedPng;
            else
            {
                var imgPath = _options.ImagePath ?? _result.ImagePath;
                _options.AnnotatedImagePng = !string.IsNullOrWhiteSpace(imgPath) && imgPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : EncodeBitmapToPng(ActiveReportBitmap());
            }
        }
        else _options.AnnotatedImagePng = null;
        _options.ImageCaption = _options.UseAnnotatedImage && _annotatedPng is not null
            ? LocalizationManager.T("report.caption.annotated", lang)
            : LocalizationManager.T("report.caption.raw", lang);
        _options.ShowNominal = _showNomBox.IsChecked == true;
        _options.ShowLimits = _showLimBox.IsChecked == true;
        _options.ShowMethod = _showMethodBox.IsChecked == true;
        _options.VisibleOnly = _visibleOnlyBox.IsChecked == true;
        return _options;
    }

    public void SetCustomFieldsForVerification(string title, string company, string lot, string remarks, bool showNominal = true, bool showLimits = true, bool showMethod = true)
    {
        _titleBox.Text = title;
        _companyBox.Text = company;
        _lotBox.Text = lot;
        _remarksBox.Text = remarks;
        _showNomBox.IsChecked = showNominal;
        _showLimBox.IsChecked = showLimits;
        _showMethodBox.IsChecked = showMethod;
        RefreshTableColumns();
    }

    internal SingleReportOptions GetCurrentOptionsForVerification() => CurrentOptions();

    public void WriteXps(string path)
    {
        var opts = CurrentOptions();
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var doc = BuildPrintableDocument(opts);
        if (File.Exists(path)) File.Delete(path);
        using var pkg = Package.Open(path, FileMode.Create, FileAccess.ReadWrite);
        using var xps = new XpsDocument(pkg, CompressionOption.Normal);
        var writer = XpsDocument.CreateXpsDocumentWriter(xps);
        writer.Write(((IDocumentPaginatorSource)doc).DocumentPaginator);
    }

    private FlowDocument BuildPrintableDocument(SingleReportOptions opts, double pageWidth = 1122.5, double pageHeight = 793.7)
    {
        var usableWidth = Math.Max(300, pageWidth - 84);
        var doc = new FlowDocument
        {
            PageWidth = pageWidth, PageHeight = pageHeight, // Defaults to A4 Landscape at 96 DPI; PrintClick passes printer page size
            PagePadding = new Thickness(42),
            ColumnWidth = usableWidth,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 11.5,
            Foreground = Hex("#1F2937")
        };

        var lang = string.IsNullOrWhiteSpace(opts.Language) ? UiStrings.CurrentLanguage : opts.Language;
        string T(string key) => LocalizationManager.T(key, lang);
        string F(string key, params object[] args) => LocalizationManager.FFor(lang, key, args);
        var overall = LocalizationManager.VerdictDisplay(_result.Verdict, _result.HasWarning, lang);
        var verdictBrush = _result.Verdict == "OK" && !_result.HasWarning ? Hex("#14704E") : _result.HasWarning ? Hex("#9C6F00") : Hex("#C42B2B");

        if (opts.IncludeProgramQrCode && _qrBitmap is not null)
        {
            var headerDock = new DockPanel();
            var qrStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var qrImg = new Image { Source = _qrBitmap, Width = 68, Height = 68, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(qrImg, BitmapScalingMode.NearestNeighbor);
            qrStack.Children.Add(qrImg);
            var qrCap = string.Equals(lang, LocalizationManager.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase)
                ? "程序二维码" : "Program QR";
            qrStack.Children.Add(new TextBlock { Text = qrCap, FontSize = 8.5, Foreground = Hex("#5A6E82"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) });
            var qrCard = new Border { BorderBrush = Hex("#CBD5E1"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(3), Background = Brushes.White, Margin = new Thickness(12, 0, 0, 0), Child = qrStack };
            DockPanel.SetDock(qrCard, Dock.Right);
            headerDock.Children.Add(qrCard);

            var leftHead = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrWhiteSpace(opts.CompanyName))
                leftHead.Children.Add(new TextBlock { Text = opts.CompanyName, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E4E8C"), Margin = new Thickness(0, 0, 0, 2) });
            var titleLine = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            titleLine.Children.Add(new TextBlock { Text = opts.Title + "    ", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Hex("#1F2937") });
            titleLine.Children.Add(new TextBlock { Text = F("report.xps.overall", overall), FontSize = 15, FontWeight = FontWeights.Bold, Foreground = verdictBrush, VerticalAlignment = VerticalAlignment.Center });
            leftHead.Children.Add(titleLine);
            headerDock.Children.Add(leftHead);

            var headerWrap = new Border
            {
                BorderBrush = Hex("#EA8322"),
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(0, 0, 0, 8),
                Child = headerDock
            };
            doc.Blocks.Add(new BlockUIContainer(headerWrap) { Margin = new Thickness(0, 0, 0, 10) });
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(opts.CompanyName))
                doc.Blocks.Add(new Paragraph(new Run(opts.CompanyName)) { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E4E8C"), Margin = new Thickness(0, 0, 0, 2) });

            var headP = new Paragraph { BorderBrush = Hex("#EA8322"), BorderThickness = new Thickness(0, 0, 0, 2), Padding = new Thickness(0, 0, 0, 8), Margin = new Thickness(0, 0, 0, 10) };
            headP.Inlines.Add(new Run(opts.Title + "    ") { FontSize = 20, FontWeight = FontWeights.Bold });
            headP.Inlines.Add(new Run(F("report.xps.overall", overall))
            {
                FontSize = 15, FontWeight = FontWeights.Bold,
                Foreground = verdictBrush
            });
            doc.Blocks.Add(headP);
        }

        var metaLines = new List<string>
        {
            F("report.xps.meta1", _result.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), _result.ProgramName, _result.ElapsedMilliseconds.ToString("0.0", CultureInfo.InvariantCulture)),
            F("report.xps.meta2", string.IsNullOrEmpty(opts.LotNumber) ? "—" : opts.LotNumber, string.IsNullOrEmpty(opts.SerialNumber) ? "—" : opts.SerialNumber, string.IsNullOrEmpty(opts.OperatorName) ? "—" : opts.OperatorName)
        };
        if (!string.IsNullOrWhiteSpace(_result.RecognizedModelName)) metaLines.Add(F("report.xps.model", _result.RecognizedModelName) + (_result.SkippedIncompleteWorkpieces > 0 ? F("report.xps.skipped", _result.SkippedIncompleteWorkpieces) : ""));
        if (!string.IsNullOrEmpty(opts.Remarks)) metaLines.Add(F("report.xps.remarks", opts.Remarks));
        metaLines.Add(F("report.xps.image", _result.ImagePath));
        doc.Blocks.Add(new Paragraph(new Run(string.Join("\n", metaLines))) { FontSize = 10.5, Foreground = Hex("#374151"), Margin = new Thickness(0, 0, 0, 10) });

        var printBmp = ActiveReportBitmap();
        if (opts.IncludeImage && printBmp is not null)
        {
            var img = new Image { Source = printBmp, MaxHeight = 230, Stretch = Stretch.Uniform };
            doc.Blocks.Add(new BlockUIContainer(new Border { Background = Hex("#0D1014"), BorderBrush = Hex("#D1D5DB"), BorderThickness = new Thickness(1), Padding = new Thickness(6), Child = img }) { Margin = new Thickness(0, 0, 0, 10) });
        }
        if (opts.PolarChartPng is { Length: > 24 } polarBytes)
        {
            try
            {
                var pBmp = new BitmapImage();
                using var ms = new MemoryStream(polarBytes);
                pBmp.BeginInit(); pBmp.CacheOption = BitmapCacheOption.OnLoad; pBmp.StreamSource = ms; pBmp.EndInit(); pBmp.Freeze();
                var pImg = new Image { Source = pBmp, MaxHeight = 210, Stretch = Stretch.Uniform };
                doc.Blocks.Add(new BlockUIContainer(new Border { Background = Hex("#0D1014"), BorderBrush = Hex("#D1D5DB"), BorderThickness = new Thickness(1), Padding = new Thickness(6), Child = pImg }) { Margin = new Thickness(0, 0, 0, 10) });
            }
            catch { }
        }

        var colSpec = new List<(string Header, double Weight, Func<Row, string> Value, bool IsVerdict)>
        {
            (T("report.col.item"), 210, r => r.Name, false),
            (T("report.col.measured"), 95, r => r.ValueText, false),
            (T("report.col.unit"), 50, r => r.Unit, false)
        };
        if (opts.ShowNominal) colSpec.Add((T("report.col.nominal"), 85, r => r.NominalText, false));
        if (opts.ShowLimits)
        {
            colSpec.Add((T("report.col.lower"), 85, r => r.LowerText, false));
            colSpec.Add((T("report.col.upper"), 85, r => r.UpperText, false));
        }
        colSpec.Add((T("report.col.verdict"), 72, r => r.Verdict, true));
        if (opts.ShowMethod) colSpec.Add((T("report.col.notes"), 350, r => r.Message, false));

        var totalWeight = colSpec.Sum(c => c.Weight);
        var tbl = new Table { CellSpacing = 0, BorderBrush = Hex("#CBD5E1"), BorderThickness = new Thickness(0.5) };
        foreach (var col in colSpec)
            tbl.Columns.Add(new TableColumn { Width = new GridLength(Math.Max(36, usableWidth * col.Weight / totalWeight)) });
        var rg = new TableRowGroup(); tbl.RowGroups.Add(rg);

        static TableCell MakeCell(string txt, bool header = false, Brush? fg = null) => new(new Paragraph(new Run(txt)) { Margin = new Thickness(0) })
        {
            Padding = new Thickness(6, 4, 6, 4),
            BorderBrush = Hex("#CBD5E1"), BorderThickness = new Thickness(0.5),
            Background = header ? Hex("#E8EEF5") : Brushes.White,
            FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = fg ?? Hex("#1F2937"),
            FontSize = 10.5
        };

        var hdr = new TableRow();
        foreach (var col in colSpec) hdr.Cells.Add(MakeCell(col.Header, true));
        rg.Rows.Add(hdr);

        foreach (var r in BuildRows())
        {
            if (opts.VisibleOnly && !r.IsVisibleItem) continue;
            var tr = new TableRow();
            var vDisp = LocalizationManager.VerdictDisplay(r.Verdict, false, lang);
            var vBrush = r.Verdict == "OK" ? Hex("#14704E") : r.Verdict == "警告OK" ? Hex("#9C6F00") : r.Verdict == "NG" ? Hex("#C42B2B") : Hex("#64748B");
            foreach (var col in colSpec)
                tr.Cells.Add(col.IsVerdict ? MakeCell(vDisp, false, vBrush) : MakeCell(col.Value(r)));
            rg.Rows.Add(tr);
        }
        doc.Blocks.Add(tbl);
        doc.Blocks.Add(new Paragraph(new Run(T("report.footer.xps"))) { FontSize = 9.5, Foreground = Hex("#6B7280"), Margin = new Thickness(0, 10, 0, 0) });
        return doc;
    }

    private static Style BuildReportRowStyle()
    {
        var style = new Style(typeof(DataGridRow));
        var ng = new DataTrigger { Binding = new Binding("Verdict"), Value = "NG" };
        ng.Setters.Add(new Setter(ForegroundProperty, Hex("#C42B2B")));
        ng.Setters.Add(new Setter(BackgroundProperty, Hex("#FFF1F1")));
        ng.Setters.Add(new Setter(FontWeightProperty, FontWeights.SemiBold));
        var warn = new DataTrigger { Binding = new Binding("Verdict"), Value = "警告OK" };
        warn.Setters.Add(new Setter(ForegroundProperty, Hex("#9C7500")));
        warn.Setters.Add(new Setter(BackgroundProperty, Hex("#FFFBE6")));
        var fail = new DataTrigger { Binding = new Binding("Verdict"), Value = "未测出" };
        fail.Setters.Add(new Setter(ForegroundProperty, Hex("#9E6A0E")));
        fail.Setters.Add(new Setter(BackgroundProperty, Hex("#FFF8E6")));
        var ok = new DataTrigger { Binding = new Binding("Verdict"), Value = "OK" };
        ok.Setters.Add(new Setter(ForegroundProperty, Hex("#14704E")));
        var r = new DataTrigger { Binding = new Binding("Verdict"), Value = "参考" };
        r.Setters.Add(new Setter(ForegroundProperty, Hex("#475569")));
        style.Triggers.Add(ng);
        style.Triggers.Add(warn);
        style.Triggers.Add(fail);
        style.Triggers.Add(ok);
        style.Triggers.Add(r);
        return style;
    }

    private static void Column(DataGrid grid, string title, string property, double width, bool star = false, bool withTooltip = false)
    {
        var col = new DataGridTextColumn { Header = title, Binding = new Binding(property), Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width) };
        if (withTooltip)
        {
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            textStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(property)));
            col.ElementStyle = textStyle;
        }
        grid.Columns.Add(col);
    }

    private void SaveHtmlClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "保存 HTML 测量报告", Filter = "HTML 报告|*.html", FileName = "REPORT-" + DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss") + ".html" };
        if (dialog.ShowDialog(this) == true)
        {
            try { SingleMeasurementReport.WriteHtml(_result, dialog.FileName, CurrentOptions()); _status.Text = "已保存 HTML 报告：" + dialog.FileName; }
            catch (Exception ex) { _status.Text = "HTML 报告未保存：" + ex.Message; }
        }
    }

    private void SaveXpsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "保存 XPS 测量报告", Filter = "XPS 文档|*.xps", FileName = "REPORT-" + DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss") + ".xps" };
        if (dialog.ShowDialog(this) == true)
        {
            try { WriteXps(dialog.FileName); _status.Text = "已保存 XPS 报告：" + dialog.FileName; }
            catch (Exception ex) { _status.Text = "XPS 报告未保存：" + ex.Message; }
        }
    }

    private void SaveXlsxClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "保存 Excel 测量报告", Filter = "Excel 工作簿|*.xlsx", FileName = "REPORT-" + DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss") + ".xlsx" };
        if (dialog.ShowDialog(this) == true)
        {
            try { ExportFormats.WriteXlsxReport(_result, dialog.FileName, CurrentOptions()); _status.Text = "已保存 Excel (.xlsx) 报告：" + dialog.FileName; }
            catch (Exception ex) { _status.Text = "Excel 报告未保存：" + ex.Message; }
        }
    }

    private void FillExcelTemplateClick(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog { Title = "选择客户自定义 Excel (.xlsx) 检验单模板", Filter = "Excel 模板|*.xlsx" };
        if (open.ShowDialog(this) != true) return;
        var save = new SaveFileDialog { Title = "保存填表后的 Excel 检验单", Filter = "Excel 工作簿|*.xlsx", FileName = "FILLED-" + DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss") + ".xlsx" };
        if (save.ShowDialog(this) != true) return;
        try { ExportFormats.FillXlsxTemplate(open.FileName, _result, save.FileName, CurrentOptions()); _status.Text = "已完成 Excel 模板填表：" + save.FileName; }
        catch (Exception ex) { _status.Text = "模板填表失败：" + ex.Message; }
    }

    private void ExportSampleTemplateClick(object sender, RoutedEventArgs e)
    {
        var save = new SaveFileDialog { Title = "导出示例 Excel 检验单模板", Filter = "Excel 模板|*.xlsx", FileName = "检验单模板-示例.xlsx" };
        if (save.ShowDialog(this) != true) return;
        try { ExportFormats.WriteSampleXlsxTemplate(save.FileName); _status.Text = "已生成示例 Excel 模板（可用 Excel 自行调整样式并保留 {{占位符}}）：" + save.FileName; }
        catch (Exception ex) { _status.Text = "生成模板失败：" + ex.Message; }
    }

    private void SaveQdasClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "导出 Q-DAS 数据文件", Filter = "Q-DAS ASCII 文件|*.dfq", FileName = "QDAS-" + DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss") + ".dfq" };
        if (dialog.ShowDialog(this) == true)
        {
            try { ExportFormats.WriteQdasDfq(_result, dialog.FileName, CurrentOptions()); _status.Text = "已导出 Q-DAS (.dfq)：" + dialog.FileName; }
            catch (Exception ex) { _status.Text = "Q-DAS 导出失败：" + ex.Message; }
        }
    }

    private void PrintClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var pd = new PrintDialog();
            if (pd.ShowDialog() != true) return;
            var doc = BuildPrintableDocument(CurrentOptions(), pd.PrintableAreaWidth, pd.PrintableAreaHeight);
            pd.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, _options.Title);
            _status.Text = "已提交打印任务（若选择 Microsoft Print to PDF 则已生成 PDF）。";
        }
        catch (Exception ex) { _status.Text = "打印未完成：" + ex.Message; }
    }

    private sealed record Row(ItemResult Item, string Prefix, int Decimals)
    {
        public bool IsVisibleItem => Item.Visible;
        private string N(double? value) => value is { } n && double.IsFinite(n) ? n.ToString("0." + new string('#', Math.Clamp(Decimals, 1, 6)), CultureInfo.InvariantCulture) : "—";
        public string Name => Prefix + Item.Name; public string ValueText => SingleMeasurementReport.MeasurementText(Item, Decimals); public string Unit => Item.Unit; public string NominalText => SingleMeasurementReport.IsReference(Item) ? "—" : N(Item.Nominal); public string LowerText => SingleMeasurementReport.IsReference(Item) || !Item.HasLowerLimit ? "—" : N(Item.LowerLimit); public string UpperText => SingleMeasurementReport.IsReference(Item) || !Item.HasUpperLimit ? "—" : N(Item.UpperLimit); public string Verdict => SingleMeasurementReport.VerdictText(Item);
        public string Message => string.IsNullOrWhiteSpace(Item.EvaluationMethod) ? Item.Message : string.IsNullOrWhiteSpace(Item.Message) ? Item.EvaluationMethod : $"【{Item.EvaluationMethod}】{Item.Message}";
    }
}
