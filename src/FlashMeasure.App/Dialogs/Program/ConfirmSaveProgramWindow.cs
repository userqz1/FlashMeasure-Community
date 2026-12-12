using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>
/// Pre-save program confirmation dialog showing thumbnail, template preview, measurement settings,
/// CSV auto-save path, and workpiece auto-trigger preferences.
/// </summary>
public sealed class ConfirmSaveProgramWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly BitmapSource? _referenceImage;

    private readonly Image _thumbImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _thumbPlaceholder = new()
    {
        Text = "暂无参考图像",
        Foreground = Hex("#8A96A8"),
        FontSize = 11.5,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly Image _templateImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _templatePlaceholder = new()
    {
        Text = "未启用图样搜索",
        Foreground = Hex("#8A96A8"),
        FontSize = 11.5,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly CheckBox _patternSearchChk = new()
    {
        Content = "进行模式搜索",
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 6, 0, 0)
    };
    private readonly TextBlock _patternHint = new()
    {
        FontSize = 10.5,
        Foreground = Hex("#5A6575"),
        Margin = new Thickness(0, 2, 0, 0),
        TextWrapping = TextWrapping.Wrap
    };

    private readonly CheckBox _burrNotchChk = new() { Content = "进行毛边缺口检查", FontSize = 12 };
    private readonly ComboBox _lengthDecimalsBox = new() { Width = 90, Height = 26 };
    private readonly ComboBox _angleDecimalsBox = new() { Width = 90, Height = 26 };
    private readonly ComboBox _averageCountBox = new() { Width = 96, Height = 26 };

    private readonly TextBox _programNameBox = new() { Height = 26 };
    private readonly TextBox _csvPathBox = new() { Height = 26 };
    private readonly CheckBox _positioningGuideChk = new() { Content = "显示定位指南", FontSize = 12, Margin = new Thickness(0, 2, 24, 0) };
    private readonly CheckBox _autoTriggerChk = new() { Content = "检测到测量对象时开始测量", FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };

    private static SolidColorBrush Hex(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    public ConfirmSaveProgramWindow(MeasurementProgram program, BitmapSource? referenceImage = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        _program = program;
        _referenceImage = referenceImage ?? TryLoadReferenceImage(program.ReferenceImagePath);

        Title = "确认并保存测量程序";
        Width = 650;
        Height = 600;
        MinWidth = 540;
        MinHeight = 460;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // Top Setup Green Header Bar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(46, 155, 75), Color.FromRgb(35, 128, 59), 90),
            BorderBrush = Hex("#1D6830"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 9, 14, 9)
        };
        var topStack = new StackPanel();
        topStack.Children.Add(new TextBlock
        {
            Text = "保存程序确认 — 缩略图与运行参数核对",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        });
        topStack.Children.Add(new TextBlock
        {
            Text = $"当前程序包含 {_program.Items.Count(i => i.ShowInResults)} 项测量结果（总计 {_program.Items.Count} 个要素）",
            FontSize = 11,
            Foreground = Hex("#DCFCE7"),
            Margin = new Thickness(0, 2, 0, 0)
        });
        topBar.Child = topStack;
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        // Footer Bar
        var footer = new Border
        {
            Background = Hex("#DFE3E8"),
            BorderBrush = Hex("#A7AFB9"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var footerActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(0, 0, 8, 0) };
        var saveBtn = new Button { Content = "确定并保存", IsDefault = true, Padding = new Thickness(20, 5, 20, 5), Margin = new Thickness(0) };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primaryStyle)
            saveBtn.Style = primaryStyle;
        saveBtn.Click += Save_Click;
        footerActions.Children.Add(cancelBtn);
        footerActions.Children.Add(saveBtn);
        footer.Child = footerActions;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Main Scrollable Body
        var body = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        outer.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        // Top side-by-side dark frames: Thumbnail & Pattern Image
        var previewGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var thumbGrp = new GroupBox { Header = "缩略图", Margin = new Thickness(0) };
        var thumbStack = new StackPanel();
        var thumbFrame = CreateDarkViewport(_thumbImage, _thumbPlaceholder);
        thumbStack.Children.Add(thumbFrame);
        thumbStack.Children.Add(new TextBlock
        {
            Text = _referenceImage is not null
                ? $"参考视场：{_referenceImage.PixelWidth} × {_referenceImage.PixelHeight} px"
                : "未加载参考图像",
            FontSize = 10.5,
            Foreground = Hex("#5A6575"),
            Margin = new Thickness(0, 6, 0, 0)
        });
        thumbGrp.Content = thumbStack;
        Grid.SetColumn(thumbGrp, 0);
        previewGrid.Children.Add(thumbGrp);

        var tplGrp = new GroupBox { Header = "图样图像", Margin = new Thickness(0) };
        var tplStack = new StackPanel();
        var tplFrame = CreateDarkViewport(_templateImage, _templatePlaceholder);
        tplStack.Children.Add(tplFrame);
        tplStack.Children.Add(_patternSearchChk);
        tplStack.Children.Add(_patternHint);
        tplGrp.Content = tplStack;
        Grid.SetColumn(tplGrp, 2);
        previewGrid.Children.Add(tplGrp);
        body.Children.Add(previewGrid);

        // Middle Group: 测量相关设定
        var measGrp = new GroupBox { Header = "测量相关设定", Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(10, 8, 10, 8) };
        var measStack = new StackPanel();

        // Datum status row
        var datumRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var datumLabel = new TextBlock { Text = "基准坐标状态：", Width = 112, FontSize = 11.5, Foreground = Hex("#4B5563") };
        DockPanel.SetDock(datumLabel, Dock.Left);
        datumRow.Children.Add(datumLabel);
        var (datumStatusText, datumEnabled) = DescribeDatum(_program);
        var datumBadge = new Border
        {
            Background = Hex(datumEnabled ? "#ECFDF5" : "#F3F4F6"),
            BorderBrush = Hex(datumEnabled ? "#86EFAC" : "#D1D5DB"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(8, 3, 10, 3),
            Child = new TextBlock
            {
                Text = datumStatusText,
                FontSize = 11.5,
                FontWeight = datumEnabled ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Hex(datumEnabled ? "#166534" : "#6B7280")
            }
        };
        datumRow.Children.Add(datumBadge);
        measStack.Children.Add(datumRow);

        _burrNotchChk.Margin = new Thickness(0, 0, 0, 10);
        measStack.Children.Add(_burrNotchChk);

        // Numeric dropdowns row: Length decimals, Angle decimals, Average count
        var numGrid = new Grid();
        numGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        for (var d = 1; d <= 6; d++) _lengthDecimalsBox.Items.Add(d);
        for (var d = 1; d <= 4; d++) _angleDecimalsBox.Items.Add(d);
        for (var c = 1; c <= 20; c++) _averageCountBox.Items.Add(c);

        AddLabeledField(numGrid, 0, "距离小数位数 (1～6)", _lengthDecimalsBox);
        AddLabeledField(numGrid, 1, "角度小数位数 (1～4)", _angleDecimalsBox);
        AddLabeledField(numGrid, 2, "图像测量平均次数 (实时相机 1～20 帧)", _averageCountBox);
        measStack.Children.Add(numGrid);

        measGrp.Content = measStack;
        body.Children.Add(measGrp);

        // Bottom Group: 相关数据保存与运行设定
        var saveGrp = new GroupBox { Header = "相关数据保存与运行设定", Margin = new Thickness(0), Padding = new Thickness(10, 8, 10, 8) };
        var saveStack = new StackPanel();

        saveStack.Children.Add(new TextBlock { Text = "程序名称", FontSize = 11, Foreground = Hex("#4B5563") });
        _programNameBox.Margin = new Thickness(0, 2, 0, 8);
        saveStack.Children.Add(_programNameBox);

        saveStack.Children.Add(new TextBlock { Text = "指定 CSV 自动保存目的地（留空则不自动追加写入）", FontSize = 11, Foreground = Hex("#4B5563") });
        var csvRow = new DockPanel { Margin = new Thickness(0, 2, 0, 8) };
        var clearCsvBtn = new Button { Content = "清除", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 0, 0, 0), Height = 26 };
        clearCsvBtn.Click += (_, _) => _csvPathBox.Text = "";
        var browseCsvBtn = new Button { Content = "参照…", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), Height = 26 };
        browseCsvBtn.Click += BrowseCsv_Click;
        DockPanel.SetDock(clearCsvBtn, Dock.Right);
        DockPanel.SetDock(browseCsvBtn, Dock.Right);
        csvRow.Children.Add(clearCsvBtn);
        csvRow.Children.Add(browseCsvBtn);
        _csvPathBox.Margin = new Thickness(0);
        csvRow.Children.Add(_csvPathBox);
        saveStack.Children.Add(csvRow);

        var runFlagsRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        runFlagsRow.Children.Add(_positioningGuideChk);
        // AutoTriggerOnWorkpiece UI hidden in Trial Edition until real workpiece presence detector lands in Batch 3
        _autoTriggerChk.Visibility = Visibility.Collapsed;
        saveStack.Children.Add(runFlagsRow);

        saveGrp.Content = saveStack;
        body.Children.Add(saveGrp);

        LoadFromProgram();
        _patternSearchChk.Checked += (_, _) => RefreshTemplatePreview();
        _patternSearchChk.Unchecked += (_, _) => RefreshTemplatePreview();
    }

    private void LoadFromProgram()
    {
        if (_referenceImage is not null)
        {
            _thumbImage.Source = _referenceImage;
            _thumbPlaceholder.Visibility = Visibility.Collapsed;
        }

        var hasModel = !string.IsNullOrWhiteSpace(_program.Template.ModelPath) && File.Exists(_program.Template.ModelPath);
        _patternSearchChk.IsEnabled = hasModel;
        _patternSearchChk.IsChecked = hasModel && _program.Template.Enabled;
        _burrNotchChk.IsChecked = _program.EnableBurrNotchCheck;
        _lengthDecimalsBox.SelectedItem = Math.Clamp(_program.LengthDecimals ?? 3, 1, 6);
        _angleDecimalsBox.SelectedItem = Math.Clamp(_program.AngleDecimals ?? 2, 1, 4);
        _averageCountBox.SelectedItem = Math.Clamp(_program.AverageCount <= 0 ? 1 : _program.AverageCount, 1, 20);
        _programNameBox.Text = _program.Name ?? "";
        _csvPathBox.Text = _program.AutoSaveCsvPath ?? "";
        _positioningGuideChk.IsChecked = _program.ShowPositioningGuide;
        _autoTriggerChk.IsChecked = _program.AutoTriggerOnWorkpiece;

        RefreshTemplatePreview();
    }

    private void RefreshTemplatePreview()
    {
        var enabled = _patternSearchChk.IsChecked == true;
        if (!enabled)
        {
            _templateImage.Source = null;
            _templatePlaceholder.Text = "未启用模式搜索";
            _templatePlaceholder.Visibility = Visibility.Visible;
            _patternHint.Text = "关闭后将按固定像素坐标执行检测。";
            return;
        }

        var cropped = TryCropTemplatePreview(_referenceImage, _program.Template.Roi);
        if (cropped is not null)
        {
            _templateImage.Source = cropped;
            _templatePlaceholder.Visibility = Visibility.Collapsed;
            _patternHint.Text = $"图样区域：{cropped.PixelWidth} × {cropped.PixelHeight} px · 最低匹配分数 {_program.Template.MinScore:0.##}";
        }
        else
        {
            _templateImage.Source = null;
            _templatePlaceholder.Text = "尚未注册定位图样";
            _templatePlaceholder.Visibility = Visibility.Visible;
            _patternHint.Text = "提示：若尚未框选定位图样，保存后请在工作台完成图样注册。";
        }
    }

    private void BrowseCsv_Click(object sender, RoutedEventArgs e)
    {
        var safeName = string.Concat((string.IsNullOrWhiteSpace(_programNameBox.Text) ? "测量结果" : _programNameBox.Text.Trim())
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dlg = new SaveFileDialog
        {
            Title = "指定 CSV 自动保存目标文件",
            Filter = "CSV 数据文件|*.csv",
            FileName = safeName + ".csv",
            OverwritePrompt = false
        };
        if (!string.IsNullOrWhiteSpace(_csvPathBox.Text))
        {
            try
            {
                var dir = Path.GetDirectoryName(_csvPathBox.Text);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    dlg.InitialDirectory = dir;
            }
            catch { }
        }
        if (dlg.ShowDialog(this) == true)
            _csvPathBox.Text = dlg.FileName;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = (_programNameBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            UiDialog.Show(this, "请输入测量程序名称。", "保存确认", MessageBoxButton.OK, MessageBoxImage.Warning);
            _programNameBox.Focus();
            return;
        }

        var hasModel = !string.IsNullOrWhiteSpace(_program.Template.ModelPath) && File.Exists(_program.Template.ModelPath);
        _program.Name = name;
        _program.Template.Enabled = hasModel && _patternSearchChk.IsChecked == true;
        _program.EnableBurrNotchCheck = _burrNotchChk.IsChecked == true;
        _program.LengthDecimals = _lengthDecimalsBox.SelectedItem is int ld ? ld : 3;
        _program.AngleDecimals = _angleDecimalsBox.SelectedItem is int ad ? ad : 2;
        _program.AverageCount = _averageCountBox.SelectedItem is int avg ? Math.Clamp(avg, 1, 20) : 1;
        _program.AutoSaveCsvPath = (_csvPathBox.Text ?? "").Trim();
        _program.ShowPositioningGuide = _positioningGuideChk.IsChecked == true;
        // Preserve existing _program.AutoTriggerOnWorkpiece value unchanged while UI toggle is hidden in Trial Edition

        DialogResult = true;
    }

    private static Border CreateDarkViewport(Image img, TextBlock placeholder)
    {
        var grid = new Grid { Height = 136 };
        grid.Children.Add(img);
        grid.Children.Add(placeholder);
        return new Border
        {
            Background = Hex("#12161D"),
            BorderBrush = Hex("#3A4350"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(4),
            Child = grid
        };
    }

    private static void AddLabeledField(Grid grid, int col, string label, Control field)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, col < 2 ? 12 : 0, 0) };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#4B5563") });
        field.HorizontalAlignment = HorizontalAlignment.Left;
        field.Margin = new Thickness(0, 3, 0, 0);
        sp.Children.Add(field);
        Grid.SetColumn(sp, col);
        grid.Children.Add(sp);
    }

    private static (string Text, bool Enabled) DescribeDatum(MeasurementProgram program)
    {
        if (program.Datum is null || !program.Datum.Enabled)
            return ("未设定（使用图像默认坐标系）", false);

        string NameOf(string id) =>
            program.Items.FirstOrDefault(i => i.Id == id)?.Name ?? (string.IsNullOrWhiteSpace(id) ? "—" : id);

        var detail = program.Datum.Mode switch
        {
            "two-lines" => $"二直线正交基准（{NameOf(program.Datum.LineItemId)} × {NameOf(program.Datum.SecondLineItemId)}）",
            "line-point" => $"直线与点基准（方向：{NameOf(program.Datum.LineItemId)} / 原点：{NameOf(program.Datum.PointItemId)}）",
            "best-fit" => $"最佳拟合基准（{program.Datum.BestFitItemIds.Count} 要素）",
            _ => $"单直线基准（{NameOf(program.Datum.LineItemId)}）"
        };
        if (program.Datum.ReverseXAxis) detail += " [X轴反转]";
        return ($"已设定 · {detail}", true);
    }

    private static BitmapSource? TryLoadReferenceImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryCropTemplatePreview(BitmapSource? src, MeasurementRoi? roi)
    {
        if (src is null || roi is null) return null;
        var left = (int)Math.Floor(Math.Min(roi.X1, roi.X2));
        var right = (int)Math.Ceiling(Math.Max(roi.X1, roi.X2));
        var top = (int)Math.Floor(Math.Min(roi.Y1, roi.Y2));
        var bottom = (int)Math.Ceiling(Math.Max(roi.Y1, roi.Y2));

        left = Math.Clamp(left, 0, Math.Max(0, src.PixelWidth - 1));
        top = Math.Clamp(top, 0, Math.Max(0, src.PixelHeight - 1));
        right = Math.Clamp(right, left, src.PixelWidth);
        bottom = Math.Clamp(bottom, top, src.PixelHeight);

        var w = right - left;
        var h = bottom - top;
        if (w < 4 || h < 4) return null;

        try
        {
            return new CroppedBitmap(src, new Int32Rect(left, top, w, h));
        }
        catch
        {
            return null;
        }
    }
}
