using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Thumbnail-grid Program Browser for .fmprog, .fmint, and .fmrec files with QR report recall and workpiece image search.</summary>
public sealed class ProgramBrowserWindow : Window
{
    private readonly string _dataDir;
    private readonly string _samplesDir;
    private readonly bool _allowIntegration;
    private readonly bool _allowWrite;
    private string _currentDir;
    private readonly TextBox _searchBox = new() { Height = 25, Padding = new Thickness(6, 2, 6, 2), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _subFolderCombo = new() { Height = 25, Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBox _newFolderBox = new() { Height = 24, Padding = new Thickness(5, 1, 5, 1), VerticalContentAlignment = VerticalAlignment.Center };
    private bool _syncingFolders;
    private readonly TextBlock _dirText = new() { FontSize = 11, Foreground = Hex("#4B5563"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBlock _countBadge = new() { FontSize = 11, Foreground = Hex("#1D5696"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _quickStatus = new() { FontSize = 10.5, Foreground = Hex("#3A4C63"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ListBox _grid = new()
    {
        Background = Hex("#F3F5F8"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1),
        Padding = new Thickness(6), SelectionMode = SelectionMode.Single
    };
    private readonly Image _previewImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _previewEmpty = new() { Text = "无缩略图预览", Foreground = Hex("#8C99A8"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _metaTitle = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E"), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _metaBody = new() { FontSize = 11, Foreground = Hex("#46515E"), TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _selectedPathBox = new() { FontSize = 11, Foreground = Hex("#2F3844"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _openBtn = new() { Content = "打开", IsDefault = true, IsEnabled = false, Padding = new Thickness(20, 5, 20, 5) };
    private readonly Button _exportPkgBtn = new() { Content = "导出程序包…", Padding = new Thickness(6, 3, 6, 3), FontSize = 11, Margin = new Thickness(0, 0, 4, 3), IsEnabled = false, ToolTip = "将选中程序及配套资源打包为 .zip" };
    private List<ProgramEntry> _allEntries = [];

    /// <summary>Optional callback provided by MainWindow to search matching programs using the currently loaded workpiece image.</summary>
    public Func<string?>? OnSearchByImage { get; set; }
    public Func<Task<string?>>? OnSearchByImageAsync { get; set; }

    public string? SelectedPath { get; private set; }
    public int EntryCount => _grid.Items.Count;

    private sealed class ProgramEntry
    {
        public string FilePath { get; init; } = "";
        public string Name { get; init; } = "";
        public string Extension { get; init; } = "";
        public string Summary { get; init; } = "";
        public string Details { get; init; } = "";
        public BitmapSource? Thumbnail { get; init; }
        public Visibility PlaceholderVisibility => Thumbnail is null ? Visibility.Visible : Visibility.Collapsed;
        public string PlaceholderLabel => Extension == ".fmint" ? "整合方案\n.fmint" : Extension == ".fmrec" ? "多模板识别\n.fmrec" : "无预览图";
        public DateTime Modified { get; init; }
    }

    private static Grid WrapWithPlaceholder(TextBox box, string placeholder, Thickness? containerMargin = null)
    {
        var grid = new Grid { Margin = containerMargin ?? new Thickness(0) };
        var hint = new TextBlock
        {
            Text = placeholder,
            FontSize = 11,
            Foreground = Hex("#8C96A3"),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 6, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        void Sync() => hint.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        Sync();
        grid.Children.Add(box);
        grid.Children.Add(hint);
        return grid;
    }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public ProgramBrowserWindow(string dataDir, bool allowIntegration, bool allowWrite = true)
    {
        _dataDir = Path.GetFullPath(dataDir);
        _samplesDir = Path.Combine(AppContext.BaseDirectory, "samples");
        _allowIntegration = allowIntegration;
        _allowWrite = allowWrite;
        _currentDir = _dataDir;

        Title = allowIntegration ? "打开测量设定数据 / 整合 / 型号识别方案" : "打开测量设定数据";
        Width = 960; Height = 650; MinWidth = 840; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // Top Header (Blue for Continuous, Green for Setup)
        var header = new Border
        {
            Background = allowIntegration
                ? new LinearGradientBrush(Color.FromRgb(51, 136, 220), Color.FromRgb(34, 107, 184), 90)
                : new LinearGradientBrush(Color.FromRgb(52, 168, 83), Color.FromRgb(39, 136, 65), 90),
            BorderBrush = allowIntegration ? Hex("#1A5594") : Hex("#1F6F34"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var hDock = new DockPanel();
        var hTitle = new StackPanel();
        hTitle.Children.Add(new TextBlock { Text = Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        hTitle.Children.Add(new TextBlock { Text = "从缩略图列表选择测量设定文件，或通过报告二维码 / 当前工件图像快速匹配打开", FontSize = 10.5, Foreground = Hex("#E6F1FA"), Margin = new Thickness(0, 2, 0, 0) });
        hDock.Children.Add(hTitle);
        header.Child = hDock;
        DockPanel.SetDock(header, Dock.Top); outer.Children.Add(header);

        // Bottom Action Strip
        var footer = new Border { Background = Hex("#DCE0E6"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var fDock = new DockPanel();
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var sysBrowse = new Button { Content = "浏览系统文件…", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        sysBrowse.Click += (_, _) => BrowseWithSystemDialog();
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5) };
        _openBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _openBtn.Click += (_, _) => CommitSelection();
        rightBtns.Children.Add(sysBrowse); rightBtns.Children.Add(cancelBtn); rightBtns.Children.Add(_openBtn);
        DockPanel.SetDock(rightBtns, Dock.Right); fDock.Children.Add(rightBtns);
        fDock.Children.Add(_selectedPathBox);
        footer.Child = fDock;
        DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        // Main Split: Left Preview + Info | Right Folder Bar + Thumbnail Grid
        var main = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.Children.Add(main);

        // Left Pane: Square Preview + Metadata
        var leftPanel = new DockPanel();
        var folderShortcuts = new Border { Background = Hex("#EDF0F4"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 8) };
        var scStack = new StackPanel();
        scStack.Children.Add(new TextBlock { Text = "程序分类目录与导入导出", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#3A4552"), Margin = new Thickness(0, 0, 0, 4) });
        var scRow = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var btnData = new Button { Content = "本机程序库", Padding = new Thickness(6, 3, 6, 3), FontSize = 11, Margin = new Thickness(0, 0, 4, 3) };
        btnData.Click += (_, _) => LoadDirectory(_dataDir);
        var btnSamples = new Button { Content = "内置示例", Padding = new Thickness(6, 3, 6, 3), FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };
        btnSamples.Click += (_, _) => LoadDirectory(_samplesDir);
        _exportPkgBtn.Click += (_, _) => ExportSelectedZip();
        var btnImportPkg = new Button { Content = "导入程序包…", Padding = new Thickness(6, 3, 6, 3), FontSize = 11, Margin = new Thickness(0, 0, 0, 3), ToolTip = "从 .zip 程序包解压导入当前目录", IsEnabled = _allowWrite };
        btnImportPkg.Click += (_, _) => ImportZipIntoCurrent();
        scRow.Children.Add(btnData); scRow.Children.Add(btnSamples); scRow.Children.Add(_exportPkgBtn); scRow.Children.Add(btnImportPkg);
        scStack.Children.Add(scRow);

        _subFolderCombo.SelectionChanged += (_, _) =>
        {
            if (_syncingFolders || _subFolderCombo.SelectedItem is not FolderChoice fc) return;
            LoadDirectory(fc.FullPath, refreshSubfolderList: false);
        };
        scStack.Children.Add(_subFolderCombo);
        var newFolderRow = new DockPanel();
        var addFolderBtn = new Button { Content = "+ 新建分类", Padding = new Thickness(8, 2, 8, 2), FontSize = 10.5, IsEnabled = _allowWrite };
        _newFolderBox.IsEnabled = _allowWrite;
        void TryCreateSubfolder()
        {
            if (!_allowWrite || !AccessGuard.EnsureSettingsAccess(this)) return;
            try { CreateSubfolder(_newFolderBox.Text); }
            catch (Exception ex) { UiDialog.Show(this, ex.Message, "新建分类", MessageBoxButton.OK, MessageBoxImage.Information); }
        }
        addFolderBtn.Click += (_, _) => TryCreateSubfolder();
        _newFolderBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; TryCreateSubfolder(); } };
        DockPanel.SetDock(addFolderBtn, Dock.Right); newFolderRow.Children.Add(addFolderBtn);
        newFolderRow.Children.Add(WrapWithPlaceholder(_newFolderBox, "输入新分类名称…", new Thickness(0, 0, 4, 0)));
        scStack.Children.Add(newFolderRow);
        folderShortcuts.Child = scStack;
        DockPanel.SetDock(folderShortcuts, Dock.Top); leftPanel.Children.Add(folderShortcuts);

        var previewFrame = new Border { Height = 236, Background = Hex("#0D1014"), BorderBrush = Hex("#8C96A3"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8) };
        var previewGrid = new Grid();
        previewGrid.Children.Add(_previewImage);
        previewGrid.Children.Add(_previewEmpty);
        previewFrame.Child = previewGrid;
        DockPanel.SetDock(previewFrame, Dock.Top); leftPanel.Children.Add(previewFrame);

        var metaBorder = new Border { Background = Brushes.White, BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8) };
        var metaScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var metaStack = new StackPanel();
        metaStack.Children.Add(_metaTitle);
        metaStack.Children.Add(_metaBody);
        metaScroll.Content = metaStack;
        metaBorder.Child = metaScroll;
        leftPanel.Children.Add(metaBorder);
        main.Children.Add(leftPanel);

        // Right Pane: Filter Bar + Quick Recall Strip + WrapPanel Thumbnail ListBox
        var rightPanel = new DockPanel();
        Grid.SetColumn(rightPanel, 2);
        main.Children.Add(rightPanel);

        var topStrip = new Border { Background = Hex("#EDF0F4"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(1), Padding = new Thickness(8, 5, 8, 6), Margin = new Thickness(0, 0, 0, 6) };
        var topStack = new StackPanel();

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dirDock = new DockPanel();
        DockPanel.SetDock(_countBadge, Dock.Right); dirDock.Children.Add(_countBadge);
        dirDock.Children.Add(_dirText);
        topGrid.Children.Add(dirDock);
        var searchHost = WrapWithPlaceholder(_searchBox, "搜索程序名称 / 备注…");
        Grid.SetColumn(searchHost, 2); topGrid.Children.Add(searchHost);
        var refreshBtn = new Button { Content = "刷新", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), FontSize = 11 };
        refreshBtn.Click += (_, _) => LoadDirectory(_currentDir);
        Grid.SetColumn(refreshBtn, 3); topGrid.Children.Add(refreshBtn);
        topStack.Children.Add(topGrid);

        // Quick recall row: Read Report QR Code + Search by Current Workpiece Image
        var recallDock = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        var qrBtn = new Button
        {
            Content = "读取报告二维码…",
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(0, 0, 6, 0),
            FontSize = 11,
            ToolTip = "从 HTML 检验报告或二维码图像读取程序标识并自动定位打开"
        };
        qrBtn.Click += (_, _) => OpenFromQrClick();
        var imgSearchBtn = new Button
        {
            Content = "按当前工件图像搜索…",
            Padding = new Thickness(10, 3, 10, 3),
            FontSize = 11,
            ToolTip = "根据当前画面中的工件图像特征自动搜索匹配的测量程序"
        };
        imgSearchBtn.Click += (_, _) => SearchByImageClick();
        Loaded += (_, _) =>
        {
            var canSearchByImg = OnSearchByImage is not null || OnSearchByImageAsync is not null;
            imgSearchBtn.IsEnabled = canSearchByImg;
            imgSearchBtn.ToolTip = canSearchByImg
                ? "根据当前画面中的工件图像特征自动搜索匹配的测量程序"
                : "请在已载入工件图像或连接相机的工作台中使用按当前图像搜索";
        };
        DockPanel.SetDock(qrBtn, Dock.Left);
        DockPanel.SetDock(imgSearchBtn, Dock.Left);
        recallDock.Children.Add(qrBtn);
        recallDock.Children.Add(imgSearchBtn);
        recallDock.Children.Add(_quickStatus);
        topStack.Children.Add(recallDock);

        topStrip.Child = topStack;
        DockPanel.SetDock(topStrip, Dock.Top); rightPanel.Children.Add(topStrip);

        ConfigureThumbnailList();
        rightPanel.Children.Add(_grid);

        _searchBox.TextChanged += (_, _) => ApplyFilter();
        _grid.SelectionChanged += (_, _) => UpdateSelectionPreview();
        _grid.MouseDoubleClick += (_, _) => { if (_grid.SelectedItem is ProgramEntry) CommitSelection(); };

        LoadDirectory(_currentDir);
    }

    private void ConfigureThumbnailList()
    {
        var panelFactory = new FrameworkElementFactory(typeof(WrapPanel));
        panelFactory.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
        _grid.ItemsPanel = new ItemsPanelTemplate(panelFactory);
        ScrollViewer.SetHorizontalScrollBarVisibility(_grid, ScrollBarVisibility.Disabled);

        var template = new DataTemplate(typeof(ProgramEntry));
        var card = new FrameworkElementFactory(typeof(Border));
        card.SetValue(Border.WidthProperty, 148.0);
        card.SetValue(Border.HeightProperty, 146.0);
        card.SetValue(Border.MarginProperty, new Thickness(4));
        card.SetValue(Border.PaddingProperty, new Thickness(5));
        card.SetValue(Border.BackgroundProperty, Brushes.White);
        card.SetValue(Border.BorderBrushProperty, Hex("#BCC4CF"));
        card.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        card.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));

        var stack = new FrameworkElementFactory(typeof(DockPanel));
        var thumbBorder = new FrameworkElementFactory(typeof(Border));
        thumbBorder.SetValue(DockPanel.DockProperty, Dock.Top);
        thumbBorder.SetValue(Border.HeightProperty, 88.0);
        thumbBorder.SetValue(Border.BackgroundProperty, Hex("#101419"));
        thumbBorder.SetValue(Border.BorderBrushProperty, Hex("#323B46"));
        thumbBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var thumbGrid = new FrameworkElementFactory(typeof(Grid));
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Thumbnail"));
        img.SetValue(Image.StretchProperty, Stretch.Uniform);
        thumbGrid.AppendChild(img);
        var ph = new FrameworkElementFactory(typeof(TextBlock));
        ph.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("PlaceholderLabel"));
        ph.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("PlaceholderVisibility"));
        ph.SetValue(TextBlock.ForegroundProperty, Hex("#EA8322"));
        ph.SetValue(TextBlock.FontSizeProperty, 11.5);
        ph.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        ph.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        ph.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        ph.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        thumbGrid.AppendChild(ph);
        thumbBorder.AppendChild(thumbGrid);
        stack.AppendChild(thumbBorder);

        var nameText = new FrameworkElementFactory(typeof(TextBlock));
        nameText.SetValue(DockPanel.DockProperty, Dock.Top);
        nameText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        nameText.SetValue(TextBlock.FontSizeProperty, 11.5);
        nameText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        nameText.SetValue(TextBlock.ForegroundProperty, Hex("#1F262E"));
        nameText.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        nameText.SetValue(TextBlock.MarginProperty, new Thickness(0, 5, 0, 1));
        stack.AppendChild(nameText);

        var subText = new FrameworkElementFactory(typeof(TextBlock));
        subText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Summary"));
        subText.SetValue(TextBlock.FontSizeProperty, 10.0);
        subText.SetValue(TextBlock.ForegroundProperty, Hex("#5C6775"));
        subText.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        stack.AppendChild(subText);

        card.AppendChild(stack);
        template.VisualTree = card;
        _grid.ItemTemplate = template;
    }

    private IEnumerable<string> EnumerateFiles(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, "*.fmprog", SearchOption.AllDirectories); }
        catch { yield break; }
        foreach (var f in files) if (!MainWindow.IsInsideAssetsDirectory(f)) yield return f;
        if (_allowIntegration)
        {
            IEnumerable<string> ints;
            try { ints = Directory.EnumerateFiles(dir, "*.fmint", SearchOption.AllDirectories); }
            catch { yield break; }
            foreach (var f in ints) if (!MainWindow.IsInsideAssetsDirectory(f)) yield return f;
            IEnumerable<string> recs;
            try { recs = Directory.EnumerateFiles(dir, "*.fmrec", SearchOption.AllDirectories); }
            catch { yield break; }
            foreach (var f in recs) if (!MainWindow.IsInsideAssetsDirectory(f)) yield return f;
        }
    }

    private sealed record FolderChoice(string Label, string FullPath) { public override string ToString() => Label; }

    public void LoadDirectory(string dir, bool refreshSubfolderList = true)
    {
        _currentDir = Path.GetFullPath(dir);
        _dirText.Text = "目录：" + _currentDir;
        if (refreshSubfolderList) RefreshSubfolderChoices();
        var entries = new List<ProgramEntry>();
        foreach (var file in EnumerateFiles(_currentDir).OrderByDescending(File.GetLastWriteTime))
        {
            if (TryReadEntry(file) is { } entry) entries.Add(entry);
        }
        _allEntries = entries;
        ApplyFilter();
    }

    private void RefreshSubfolderChoices()
    {
        _syncingFolders = true;
        var baseDir = _currentDir.StartsWith(_samplesDir, StringComparison.OrdinalIgnoreCase) ? _samplesDir : _dataDir;
        var list = new List<FolderChoice> { new("全部子目录（含分类）", baseDir) };
        if (Directory.Exists(baseDir))
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(baseDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(sub);
                    if (name.EndsWith(".assets", StringComparison.OrdinalIgnoreCase) ||
                        name is "records" or "setup-trials" or "single-results" or "sequence-details") continue;
                    list.Add(new("分类：" + name, sub));
                }
            }
            catch { }
        }
        _subFolderCombo.ItemsSource = list;
        _subFolderCombo.SelectedItem = list.FirstOrDefault(x => string.Equals(x.FullPath, _currentDir, StringComparison.OrdinalIgnoreCase)) ?? list[0];
        _syncingFolders = false;
    }

    public string CreateSubfolder(string folderName)
    {
        folderName = (folderName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(folderName) || folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("请输入合法的分类文件夹名称。");
        var root = _currentDir.StartsWith(_samplesDir, StringComparison.OrdinalIgnoreCase) ? _dataDir : _currentDir;
        var target = Path.Combine(root, folderName);
        Directory.CreateDirectory(target);
        _newFolderBox.Clear();
        LoadDirectory(target, refreshSubfolderList: true);
        return target;
    }

    private void OpenFromQrClick()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择含程序二维码的报告或图像文件",
            Filter = "报告或二维码图像|*.html;*.htm;*.png;*.bmp;*.jpg;*.jpeg;*.fmprog;*.fmint;*.fmrec|所有文件|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        if (TryLocateProgramFromQrFile(dlg.FileName, out var matchedPath, out var message))
        {
            _quickStatus.Text = message;
            if (!string.IsNullOrWhiteSpace(matchedPath))
            {
                SelectedPath = matchedPath;
                DialogResult = true;
            }
        }
        else
        {
            _quickStatus.Text = message;
            UiDialog.Show(this, message, "读取报告二维码", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void SearchByImageClick()
    {
        if (OnSearchByImageAsync is null && OnSearchByImage is null)
        {
            var hint = "当前未载入待测工件图像；请先在主界面载入工件图像后再使用「按当前工件图像搜索」，或通过「读取报告二维码…」快速定位程序。";
            _quickStatus.Text = "未关联当前工件图像";
            UiDialog.Show(this, hint, "按当前工件图像搜索", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            _quickStatus.Text = "正在按工件图像检索匹配程序…";
            Mouse.OverrideCursor = Cursors.Wait;
            string? matched;
            try
            {
                matched = OnSearchByImageAsync is not null ? await OnSearchByImageAsync() : OnSearchByImage!();
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            if (!string.IsNullOrWhiteSpace(matched) && File.Exists(matched))
            {
                var full = Path.GetFullPath(matched);
                SelectProgramByPath(full);
                _quickStatus.Text = "已按当前工件图像匹配程序：" + Path.GetFileNameWithoutExtension(full);
                SelectedPath = full;
                DialogResult = true;
            }
            else
            {
                _quickStatus.Text = "未匹配到与当前工件图像相符的程序";
            }
        }
        catch (Exception ex)
        {
            _quickStatus.Text = "图像搜索未完成";
            UiDialog.Show(this, "按工件图像搜索失败：" + ex.Message, "按当前工件图像搜索", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Extracts a program QR payload from an HTML report or QR image, locates the saved program, and selects it.</summary>
    public bool TryLocateProgramFromQrFile(string filePath, out string? matchedPath, out string message)
    {
        matchedPath = null;
        if (!QrCodeHelper.TryExtractProgramPayloadFromFile(filePath, out var payload))
        {
            message = "未能在所选文件中识别到有效的程序二维码信息。";
            return false;
        }
        if (!QrCodeHelper.TryParseProgramPayload(payload, out var progName, out var fileHint))
        {
            message = $"识别到二维码内容（{payload}），但不是有效的测量程序标识。";
            return false;
        }

        if (!_allowIntegration && !string.IsNullOrWhiteSpace(fileHint) &&
            Path.GetExtension(fileHint).ToLowerInvariant() is ".fmint" or ".fmrec")
        {
            message = "测量设定模式仅支持打开单个测量程序 (.fmprog)，请在连续测量模式加载整合或型号识别方案。";
            return false;
        }

        // Direct existing full path in QR payload
        if (!string.IsNullOrWhiteSpace(fileHint) && Path.IsPathFullyQualified(fileHint) && File.Exists(fileHint))
        {
            var full = Path.GetFullPath(fileHint);
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (!_allowIntegration && ext is ".fmint" or ".fmrec")
            {
                message = "测量设定模式仅支持打开单个测量程序 (.fmprog)，请在连续测量模式加载整合或型号识别方案。";
                return false;
            }
            SelectProgramByPath(full);
            matchedPath = full;
            message = $"已通过二维码定位程序：{Path.GetFileNameWithoutExtension(full)}";
            return true;
        }

        // Search across currently loaded directory, local library, and built-in samples
        var pool = new List<ProgramEntry>(_allEntries);
        var seen = new HashSet<string>(pool.Select(e => Path.GetFullPath(e.FilePath)), StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { _dataDir, _samplesDir })
        {
            if (string.Equals(root, _currentDir, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var f in EnumerateFiles(root))
            {
                var full = Path.GetFullPath(f);
                if (!seen.Add(full)) continue;
                if (TryReadEntry(full) is { } extra) pool.Add(extra);
            }
        }
        if (!_allowIntegration)
            pool = pool.Where(e => !string.Equals(e.Extension, ".fmint", StringComparison.OrdinalIgnoreCase) &&
                                   !string.Equals(e.Extension, ".fmrec", StringComparison.OrdinalIgnoreCase)).ToList();

        ProgramEntry? match = null;
        if (!string.IsNullOrWhiteSpace(fileHint))
        {
            match = pool.FirstOrDefault(e => string.Equals(e.FilePath, fileHint, StringComparison.OrdinalIgnoreCase))
                 ?? pool.FirstOrDefault(e => string.Equals(Path.GetFileName(e.FilePath), fileHint, StringComparison.OrdinalIgnoreCase));
        }
        match ??= pool.FirstOrDefault(e => string.Equals(e.Name, progName, StringComparison.OrdinalIgnoreCase))
               ?? pool.FirstOrDefault(e => string.Equals(Path.GetFileNameWithoutExtension(e.FilePath), progName, StringComparison.OrdinalIgnoreCase))
               ?? pool.FirstOrDefault(e => !string.IsNullOrEmpty(progName) && e.Name.Contains(progName, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            message = $"已识别程序二维码「{progName}」，但在本机程序库与内置示例中未找到匹配程序文件。";
            return false;
        }

        SelectProgramByPath(match.FilePath);
        matchedPath = match.FilePath;
        message = $"已通过二维码定位程序：{match.Name}";
        return true;
    }

    private void SelectProgramByPath(string fullPath)
    {
        fullPath = Path.GetFullPath(fullPath);
        var existing = _allEntries.FirstOrDefault(e => string.Equals(Path.GetFullPath(e.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                _searchBox.Text = "";
                LoadDirectory(dir);
                existing = _allEntries.FirstOrDefault(e => string.Equals(Path.GetFullPath(e.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));
            }
        }
        else if (!string.IsNullOrWhiteSpace(_searchBox.Text))
        {
            _searchBox.Text = "";
        }

        if (existing is not null)
        {
            _grid.SelectedItem = existing;
            _grid.ScrollIntoView(existing);
            UpdateSelectionPreview();
        }
    }

    private void ExportSelectedZip()
    {
        if (_grid.SelectedItem is not ProgramEntry entry) { UiDialog.Show(this, "请先选择一个测量程序。", "导出程序包"); return; }
        var d = new SaveFileDialog { Title = "导出测量程序包 (.zip)", Filter = "程序压缩包|*.zip", FileName = Path.GetFileNameWithoutExtension(entry.FilePath) + ".zip" };
        if (d.ShowDialog(this) != true) return;
        try { SettingsBackupService.ExportSingleProgramZip(entry.FilePath, d.FileName); _selectedPathBox.Text = "已导出程序包：" + d.FileName; }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ImportZipIntoCurrent()
    {
        if (!_allowWrite || !AccessGuard.EnsureSettingsAccess(this)) return;
        var d = new OpenFileDialog { Title = "导入测量程序包 (.zip)", Filter = "程序压缩包|*.zip" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var destDir = _currentDir.StartsWith(_samplesDir, StringComparison.OrdinalIgnoreCase) ? _dataDir : _currentDir;
            var imported = SettingsBackupService.ImportSingleProgramZip(d.FileName, destDir);
            LoadDirectory(destDir);
            _selectedPathBox.Text = "已导入程序：" + imported;
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static ProgramEntry? TryReadEntry(string file)
    {
        try
        {
            var info = new FileInfo(file);
            var ext = info.Extension.ToLowerInvariant();
            if (ext == ".fmrec")
            {
                var rec = RecognitionStorage.Load(file);
                var enabled = rec.Entries.Count(s => s.Enabled);
                var models = string.Join(" / ", rec.Entries.Where(s => s.Enabled).Select(s => s.Name));
                return new ProgramEntry
                {
                    FilePath = file,
                    Name = rec.Name,
                    Extension = ".fmrec",
                    Summary = $"多模板识别 · {enabled} 型号" + (rec.MultiWorkpiece ? " · 多件" : ""),
                    Details = $"类型：多模板自动型号识别 (.fmrec)\n启用型号：{enabled} / {rec.Entries.Count}（{models}）\n多件同框：{(rec.MultiWorkpiece ? $"最多 {rec.MaxWorkpieces} 件" : "单件")}\n超画面处理：{(rec.SkipOutOfBoundsWorkpieces ? "只跳过不完整残件" : "不跳过")}\n修改时间：{info.LastWriteTime:yyyy-MM-dd HH:mm}",
                    Modified = info.LastWriteTime
                };
            }
            if (ext == ".fmint")
            {
                var plan = IntegrationStorage.Load(file);
                var enabled = plan.Entries.Count(s => s.Enabled);
                return new ProgramEntry
                {
                    FilePath = file,
                    Name = plan.Name,
                    Extension = ".fmint",
                    Summary = $"整合方案 · {enabled}/{plan.Entries.Count} 步骤",
                    Details = $"类型：测量设定整合方案 (.fmint)\n启用步骤：{enabled} / {plan.Entries.Count}\n修改时间：{info.LastWriteTime:yyyy-MM-dd HH:mm}\n文件大小：{info.Length / 1024.0:0.0} KB",
                    Modified = info.LastWriteTime
                };
            }
            var program = ProgramStorage.Load(file);
            var thumb = LoadThumbnail(program.ReferenceImagePath);
            var loc = program.Template.Enabled
                ? (program.Template.MultiWorkpiece ? $"多工件定位（最多 {program.Template.MaxWorkpieces} 件）" : "单工件形状定位")
                : "固定位置";
            var unit = program.Calibration.Method == "none" ? "px" : program.Calibration.Unit;
            return new ProgramEntry
            {
                FilePath = file,
                Name = program.Name,
                Extension = ".fmprog",
                Summary = $"{program.Items.Count} 项 · {unit}" + (program.Template.MultiWorkpiece ? " · 多件" : ""),
                Details = $"类型：测量设定数据 (.fmprog)\n测量项目：{program.Items.Count} 项\n定位模式：{loc}\n测量单位：{unit}\n修改时间：{info.LastWriteTime:yyyy-MM-dd HH:mm}\n文件大小：{info.Length / 1024.0:0.0} KB",
                Thumbnail = thumb,
                Modified = info.LastWriteTime
            };
        }
        catch { return null; }
    }

    private static BitmapSource? LoadThumbnail(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 300;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private void ApplyFilter()
    {
        var q = _searchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allEntries
            : _allEntries.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(e.FilePath).Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _grid.ItemsSource = filtered;
        _countBadge.Text = $"共 {filtered.Count} 个程序";
        if (filtered.Count > 0) _grid.SelectedIndex = 0;
        else UpdateSelectionPreview();
    }

    private void UpdateSelectionPreview()
    {
        if (_grid.SelectedItem is not ProgramEntry entry)
        {
            _previewImage.Source = null;
            _previewEmpty.Visibility = Visibility.Visible;
            _metaTitle.Text = "本机程序库尚无测量程序";
            _metaBody.Text = "当前目录下暂无已保存的测量设定文件。\n\n• 请先进入「测量设定」新建并保存程序；\n• 若需演示体验，请点击上方「内置示例」或底部「浏览系统文件…」。";
            _selectedPathBox.Text = "";
            _openBtn.IsEnabled = false;
            _exportPkgBtn.IsEnabled = false;
            return;
        }
        _previewImage.Source = entry.Thumbnail;
        _previewEmpty.Visibility = entry.Thumbnail is null ? Visibility.Visible : Visibility.Collapsed;
        _metaTitle.Text = entry.Name;
        _metaBody.Text = entry.Details;
        _selectedPathBox.Text = entry.FilePath;
        _openBtn.IsEnabled = true;
        _exportPkgBtn.IsEnabled = true;
    }

    private void CommitSelection()
    {
        if (_grid.SelectedItem is not ProgramEntry entry) return;
        SelectedPath = entry.FilePath;
        DialogResult = true;
    }

    private void BrowseWithSystemDialog()
    {
        var d = new OpenFileDialog
        {
            Title = Title,
            Filter = _allowIntegration ? "测量程序 / 识别 / 整合|*.fmprog;*.fmrec;*.fmint|所有文件|*.*" : "测量程序|*.fmprog|JSON程序|*.json",
            InitialDirectory = Directory.Exists(_currentDir) ? _currentDir : AppContext.BaseDirectory
        };
        if (d.ShowDialog(this) == true)
        {
            var ext = Path.GetExtension(d.FileName).ToLowerInvariant();
            var allowed = _allowIntegration
                ? ext is ".fmprog" or ".fmrec" or ".fmint" or ".json"
                : ext is ".fmprog" or ".json";
            if (!allowed)
            {
                UiDialog.Show(this, _allowIntegration ? "请选择有效的测量程序 (.fmprog / .fmint / .fmrec) 文件。" : "测量设定模式仅支持打开 .fmprog 测量程序文件。", "文件类型不支持", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SelectedPath = d.FileName;
            DialogResult = true;
        }
    }

    public void SelectIndexForVerification(int index)
    {
        if (index >= 0 && index < _grid.Items.Count) _grid.SelectedIndex = index;
    }
}
