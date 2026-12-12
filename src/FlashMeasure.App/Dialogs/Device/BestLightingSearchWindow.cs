using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using FlashMeasure.Core.Hardware;

namespace FlashMeasure.App;

/// <summary>
/// Automatic best-lighting search dialog that evaluates 5 optical illumination presets,
/// computes Sobel edge-sharpness &amp; contrast scores from live preview bitmaps, and recommends the highest-scoring lighting recipe.
/// </summary>
public sealed class BestLightingSearchWindow : Window
{
    private readonly IlluminationRecipe _baseRecipe;
    private readonly Func<IlluminationRecipe, CancellationToken, Task<BitmapSource?>> _capturePreviewAsync;
    private readonly List<CandidateEntry> _candidates = [];
    private int _selectedIndex;
    private int _bestIndex;
    private CancellationTokenSource? _searchCts;
    private Task? _searchTask;
    private Task _restoreTask = Task.CompletedTask;
    private bool _searching;

    private readonly Button _rescanBtn = new() { Content = "重新搜索", Padding = new Thickness(12, 4, 12, 4), FontSize = 11.5 };
    private readonly Button _abortBtn = new() { Content = "停止搜索", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), FontSize = 11.5, Visibility = Visibility.Collapsed };
    private readonly Button _okBtn = new() { Content = "确定", IsDefault = true, Padding = new Thickness(20, 5, 20, 5), Margin = new Thickness(0) };

    private readonly UniformGrid _thumbGrid = new() { Columns = 2 };
    private readonly List<Border> _cardBorders = [];

    // Right inspector controls
    private readonly TextBlock _detailName = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Hex("#111827") };
    private readonly TextBlock _detailScore = new() { FontSize = 20, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), Foreground = Hex("#EA8322") };
    private readonly Border _detailBestBadge = new()
    {
        Background = Hex("#FEF3C7"),
        BorderBrush = Hex("#F59E0B"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 2, 8, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "★ 推荐最佳照明", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#B45309") }
    };
    private readonly TextBlock _detailDesc = new() { FontSize = 11, Foreground = Hex("#4B5563"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
    private readonly StackPanel _paramRows = new();

    private readonly Border _lampTop = MakeMiniLamp("上");
    private readonly Border _lampBottom = MakeMiniLamp("下");
    private readonly Border _lampLeft = MakeMiniLamp("左");
    private readonly Border _lampRight = MakeMiniLamp("右");
    private readonly Ellipse _lampCenter = new() { Width = 38, Height = 38, StrokeThickness = 2 };

    private readonly TextBlock _statusText = new() { FontSize = 11, Foreground = Hex("#4B5563") };

    public IlluminationRecipe? SelectedRecipe { get; private set; }

    private sealed class CandidateEntry
    {
        public string ModeName { get; init; } = "";
        public string Description { get; init; } = "";
        public IlluminationRecipe Recipe { get; init; } = new();
        public BitmapSource? Preview { get; set; }
        public double Score { get; set; }
        public string? ErrorMessage { get; set; }
    }

    private static SolidColorBrush Hex(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    public BestLightingSearchWindow(
        IlluminationRecipe currentRecipe,
        Func<IlluminationRecipe, CancellationToken, Task<BitmapSource?>> capturePreviewAsync)
    {
        ArgumentNullException.ThrowIfNull(currentRecipe);
        ArgumentNullException.ThrowIfNull(capturePreviewAsync);

        _baseRecipe = currentRecipe.Clone();
        _capturePreviewAsync = capturePreviewAsync;

        Title = "最佳照明自动搜索";
        Width = 980;
        Height = 680;
        MinWidth = 860;
        MinHeight = 580;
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
        var topDock = new DockPanel();
        var topRightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _abortBtn.Click += (_, _) => _searchCts?.Cancel();
        _rescanBtn.Click += async (_, _) => await RunSearchAsync();
        topRightBtns.Children.Add(_abortBtn);
        topRightBtns.Children.Add(_rescanBtn);
        DockPanel.SetDock(topRightBtns, Dock.Right);
        topDock.Children.Add(topRightBtns);

        var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLeft.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) });
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock { Text = "最佳照明自动搜索", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        titleStack.Children.Add(new TextBlock { Text = "自动评估 5 种光学照明模式的边缘梯度清晰度与对比度，推荐最佳测量照明方案", FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(0, 2, 0, 0) });
        titleLeft.Children.Add(titleStack);
        topDock.Children.Add(titleLeft);
        topBar.Child = topDock;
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
        var footDock = new DockPanel();
        var footBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(0, 0, 8, 0) };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primaryStyle)
            _okBtn.Style = primaryStyle;
        _okBtn.Click += Confirm_Click;
        footBtns.Children.Add(cancelBtn);
        footBtns.Children.Add(_okBtn);
        DockPanel.SetDock(footBtns, Dock.Right);
        footDock.Children.Add(footBtns);
        footDock.Children.Add(_statusText);
        footer.Child = footDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Main Split: Left 2-col thumbnail grid | Right parameter card
        var body = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(286) });
        outer.Children.Add(body);

        var leftScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _thumbGrid
        };
        Grid.SetColumn(leftScroll, 0);
        body.Children.Add(leftScroll);

        // Right Parameter Inspector Card
        var detailCard = new Border
        {
            Background = Hex("#F5F6F8"),
            BorderBrush = Hex("#A7AFB9"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var detailStack = new StackPanel();

        var hdrRow = new DockPanel();
        DockPanel.SetDock(_detailBestBadge, Dock.Right);
        hdrRow.Children.Add(_detailBestBadge);
        hdrRow.Children.Add(_detailName);
        detailStack.Children.Add(hdrRow);

        var scoreRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 2) };
        scoreRow.Children.Add(new TextBlock { Text = "边缘清晰度评分：", FontSize = 11.5, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 4, 3) });
        scoreRow.Children.Add(_detailScore);
        scoreRow.Children.Add(new TextBlock { Text = " / 100", FontSize = 11.5, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 0, 3) });
        detailStack.Children.Add(scoreRow);
        detailStack.Children.Add(_detailDesc);

        // Mini 4-sector lamp schematic
        var lampBox = new Border
        {
            Background = Hex("#151A22"),
            BorderBrush = Hex("#3A4454"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = BuildMiniSchematic()
        };
        detailStack.Children.Add(lampBox);

        detailStack.Children.Add(new TextBlock
        {
            Text = "选中方案详细照明与曝光参数",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Hex("#334155"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        detailStack.Children.Add(_paramRows);

        detailCard.Child = new ScrollViewer { Content = detailStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(detailCard, 2);
        body.Children.Add(detailCard);

        BuildCandidates();
        RebuildThumbnailCards();
        SelectCandidate(0);
        _statusText.Text = "正在启动异步照明评估…";
        Loaded += (_, _) => _searchTask = RunSearchAsync();
        Closed += (_, _) =>
        {
            _searchCts?.Cancel();
            if (DialogResult != true)
            {
                _restoreTask = RestoreBaseRecipeQuietlyAsync();
            }
        };
    }

    private async Task RestoreBaseRecipeQuietlyAsync()
    {
        try
        {
            if (_searchTask is { IsCompleted: false } running)
            {
                try { await running; } catch { }
            }
            await _capturePreviewAsync(_baseRecipe.Clone(), CancellationToken.None);
        }
        catch { }
    }

    private void BuildCandidates()
    {
        _candidates.Clear();

        IlluminationRecipe FromBase(Action<IlluminationRecipe> configure)
        {
            var r = _baseRecipe.Clone();
            configure(r);
            return r;
        }

        _candidates.Add(new CandidateEntry
        {
            ModeName = "原始",
            Description = "保持当前工作台照明配方作为基准对照。",
            Recipe = _baseRecipe.Clone()
        });

        _candidates.Add(new CandidateEntry
        {
            ModeName = "上方多视角",
            Description = "环光上/左/右区 85% + 弱同轴 20%，突出上侧表面结构与浅台阶边缘。",
            Recipe = FromBase(r =>
            {
                r.TransmittedEnabled = false; r.TransmittedBrightness = 0;
                r.CoaxialEnabled = true; r.CoaxialBrightness = 20;
                r.RingEnabled = true;
                r.RingTopEnabled = true; r.RingTop = 85;
                r.RingBottomEnabled = false; r.RingBottom = 0;
                r.RingLeftEnabled = true; r.RingLeft = 85;
                r.RingRightEnabled = true; r.RingRight = 85;
            })
        });

        _candidates.Add(new CandidateEntry
        {
            ModeName = "下方多视角",
            Description = "环光下/左/右区 75% + 辅助透过 20%，增强下沿及倒角过渡边缘。",
            Recipe = FromBase(r =>
            {
                r.TransmittedEnabled = true; r.TransmittedBrightness = 20;
                r.CoaxialEnabled = false; r.CoaxialBrightness = 0;
                r.RingEnabled = true;
                r.RingTopEnabled = false; r.RingTop = 0;
                r.RingBottomEnabled = true; r.RingBottom = 75;
                r.RingLeftEnabled = true; r.RingLeft = 75;
                r.RingRightEnabled = true; r.RingRight = 75;
            })
        });

        _candidates.Add(new CandidateEntry
        {
            ModeName = "缝隙环",
            Description = "四区全开 95% 低角度环形落射照明，强化表面纹理、刻线与细小台阶边界。",
            Recipe = FromBase(r =>
            {
                r.TransmittedEnabled = false; r.TransmittedBrightness = 0;
                r.CoaxialEnabled = false; r.CoaxialBrightness = 0;
                r.RingEnabled = true;
                r.RingTopEnabled = true; r.RingTop = 95;
                r.RingBottomEnabled = true; r.RingBottom = 95;
                r.RingLeftEnabled = true; r.RingLeft = 95;
                r.RingRightEnabled = true; r.RingRight = 95;
            })
        });

        _candidates.Add(new CandidateEntry
        {
            ModeName = "透过",
            Description = "高对比度 95% 背光透过照明，抑制表面反光，最适合外轮廓与通孔尺寸测量。",
            Recipe = FromBase(r =>
            {
                r.TransmittedEnabled = true; r.TransmittedBrightness = 95;
                r.CoaxialEnabled = false; r.CoaxialBrightness = 0;
                r.RingEnabled = false;
                r.RingTopEnabled = false; r.RingTop = 0;
                r.RingBottomEnabled = false; r.RingBottom = 0;
                r.RingLeftEnabled = false; r.RingLeft = 0;
                r.RingRightEnabled = false; r.RingRight = 0;
            })
        });
    }

    public async Task RunSearchAsync()
    {
        if (_searching) return;
        _searching = true;
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        _rescanBtn.IsEnabled = false;
        _okBtn.IsEnabled = false;
        _abortBtn.Visibility = Visibility.Visible;

        BuildCandidates();
        var succeeded = 0;
        var failed = 0;
        string? lastErr = null;

        try
        {
            for (var i = 0; i < _candidates.Count; i++)
            {
                if (ct.IsCancellationRequested) break;
                var c = _candidates[i];
                _statusText.Text = $"正在评估照明模式 ({i + 1}/{_candidates.Count})：{c.ModeName} …";
                try
                {
                    c.Preview = await _capturePreviewAsync(c.Recipe.Clone(), ct);
                    if (c.Preview is not null)
                    {
                        c.Score = await Task.Run(() => ComputeEdgeSharpnessScore(c.Preview), ct);
                        c.ErrorMessage = null;
                        succeeded++;
                    }
                    else
                    {
                        c.Score = 0.0;
                        c.ErrorMessage = "相机未返回预览帧";
                        failed++;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    c.Preview = null;
                    c.Score = 0.0;
                    c.ErrorMessage = ex.Message;
                    lastErr = ex.Message;
                    failed++;
                }
            }

            // Sort candidates by Score descending so the recommended winner is always top-left (index 0)
            _candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
            _bestIndex = 0;
            _selectedIndex = 0;
            RebuildThumbnailCards();
            SelectCandidate(_selectedIndex);

            if (ct.IsCancellationRequested)
            {
                _statusText.Text = $"照明搜索已中止（已完成 {succeeded}/{_candidates.Count} 项评估）。";
            }
            else if (succeeded == 0)
            {
                _statusText.Text = $"照明搜索采图失败：{lastErr ?? "未连接相机或无法抓帧"}";
            }
            else
            {
                var best = _candidates[_bestIndex];
                _statusText.Text = failed > 0
                    ? $"已完成 {succeeded}/{_candidates.Count} 种模式评估（{failed} 项失败）· 推荐：{best.ModeName}（{best.Score:0.0} 分）"
                    : $"已完成 {_candidates.Count} 种照明模式评估 · 推荐方案：{best.ModeName}（边缘清晰度 {best.Score:0.0} 分）";
            }
        }
        finally
        {
            _searching = false;
            _rescanBtn.IsEnabled = true;
            _okBtn.IsEnabled = succeeded > 0;
            _abortBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void RebuildThumbnailCards()
    {
        _thumbGrid.Children.Clear();
        _cardBorders.Clear();

        for (var i = 0; i < _candidates.Count; i++)
        {
            var idx = i;
            var c = _candidates[i];
            var isBest = i == _bestIndex;

            var card = new Border
            {
                Background = Brushes.White,
                BorderBrush = Hex("#B8C1CC"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(7),
                Cursor = Cursors.Hand
            };

            var stack = new StackPanel();

            // Header row: Name + Star badge + Score
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var scoreLbl = new TextBlock
            {
                Text = $"{c.Score:0.0} 分",
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = isBest ? Hex("#D97706") : Hex("#2C7FD0"),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(scoreLbl, Dock.Right);
            hdr.Children.Add(scoreLbl);

            var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftTitle.Children.Add(new TextBlock
            {
                Text = c.ModeName,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Hex("#1F2937")
            });
            if (isBest)
            {
                leftTitle.Children.Add(new Border
                {
                    Background = Hex("#F59E0B"),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(6, 0, 0, 0),
                    Child = new TextBlock { Text = "★ 推荐", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
                });
            }
            hdr.Children.Add(leftTitle);
            stack.Children.Add(hdr);

            // Dark image viewport
            var vpGrid = new Grid { Height = 142 };
            if (c.Preview is not null)
            {
                vpGrid.Children.Add(new Image { Source = c.Preview, Stretch = Stretch.Uniform });
            }
            else
            {
                vpGrid.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(c.ErrorMessage) ? "待评估 / 无预览" : "采图失败：" + c.ErrorMessage,
                    Foreground = string.IsNullOrWhiteSpace(c.ErrorMessage) ? Hex("#8A96A8") : Hex("#FCA5A5"),
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            var viewport = new Border
            {
                Background = Hex("#0E1218"),
                BorderBrush = Hex("#323B48"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(2),
                Child = vpGrid
            };
            stack.Children.Add(viewport);

            // Score bar (proportional fill)
            var pctScore = Math.Clamp(c.Score, 0, 100);
            var barGrid = new Grid { Height = 5 };
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pctScore, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100 - pctScore), GridUnitType.Star) });
            if (pctScore > 0)
            {
                var barFill = new Border
                {
                    Background = isBest ? Hex("#F59E0B") : Hex("#2C7FD0"),
                    CornerRadius = new CornerRadius(2.5)
                };
                Grid.SetColumn(barFill, 0);
                barGrid.Children.Add(barFill);
            }
            var barTrack = new Border
            {
                Height = 5,
                Background = Hex("#E2E8F0"),
                CornerRadius = new CornerRadius(2.5),
                Margin = new Thickness(0, 6, 0, 4),
                Child = barGrid
            };
            stack.Children.Add(barTrack);

            // Compact lighting summary
            stack.Children.Add(new TextBlock
            {
                Text = FormatCompactSummary(c.Recipe),
                FontSize = 10.5,
                Foreground = Hex("#64748B"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            card.Child = stack;
            card.MouseLeftButtonDown += (_, e) =>
            {
                SelectCandidate(idx);
                if (e.ClickCount == 2)
                    Confirm_Click(this, new RoutedEventArgs());
            };

            _cardBorders.Add(card);
            _thumbGrid.Children.Add(card);
        }
    }

    private void SelectCandidate(int index)
    {
        if (index < 0 || index >= _candidates.Count) return;
        _selectedIndex = index;

        for (var i = 0; i < _cardBorders.Count; i++)
        {
            var sel = i == _selectedIndex;
            _cardBorders[i].BorderBrush = sel ? Hex("#EA8322") : Hex("#B8C1CC");
            _cardBorders[i].BorderThickness = sel ? new Thickness(2.5) : new Thickness(1.2);
            _cardBorders[i].Background = sel ? Hex("#FFFBF5") : Brushes.White;
        }

        var c = _candidates[_selectedIndex];
        var r = c.Recipe;
        _detailName.Text = c.ModeName;
        _detailScore.Text = c.Score.ToString("0.0", CultureInfo.InvariantCulture);
        _detailBestBadge.Visibility = _selectedIndex == _bestIndex && c.Preview is not null ? Visibility.Visible : Visibility.Collapsed;
        _detailDesc.Text = c.Description;

        PaintMiniLamp(_lampTop, r.RingEnabled && r.RingTopEnabled, r.RingTop);
        PaintMiniLamp(_lampBottom, r.RingEnabled && r.RingBottomEnabled, r.RingBottom);
        PaintMiniLamp(_lampLeft, r.RingEnabled && r.RingLeftEnabled, r.RingLeft);
        PaintMiniLamp(_lampRight, r.RingEnabled && r.RingRightEnabled, r.RingRight);
        var centerAlpha = (byte)Math.Clamp((r.TransmittedEnabled ? r.TransmittedBrightness : 0) * 2.0 + (r.CoaxialEnabled ? r.CoaxialBrightness : 0) * 0.8, 18, 255);
        _lampCenter.Fill = new SolidColorBrush(Color.FromArgb(centerAlpha, 125, 211, 252));
        _lampCenter.Stroke = r.CoaxialEnabled ? Hex("#FBBF24") : Hex("#566678");

        _paramRows.Children.Clear();
        AddParamRow("透过照明（背光）", r.TransmittedEnabled ? $"{r.TransmittedBrightness}%" : "关", r.TransmittedEnabled ? r.TransmittedBrightness : 0, "#38BDF8");
        AddParamRow("同轴落射照明", r.CoaxialEnabled ? $"{r.CoaxialBrightness}%" : "关", r.CoaxialEnabled ? r.CoaxialBrightness : 0, "#FBBF24");
        AddParamRow("环形落射 · 上区", r.RingEnabled && r.RingTopEnabled ? $"{r.RingTop}%" : "关", r.RingEnabled && r.RingTopEnabled ? r.RingTop : 0, "#EA8322");
        AddParamRow("环形落射 · 下区", r.RingEnabled && r.RingBottomEnabled ? $"{r.RingBottom}%" : "关", r.RingEnabled && r.RingBottomEnabled ? r.RingBottom : 0, "#EA8322");
        AddParamRow("环形落射 · 左区", r.RingEnabled && r.RingLeftEnabled ? $"{r.RingLeft}%" : "关", r.RingEnabled && r.RingLeftEnabled ? r.RingLeft : 0, "#EA8322");
        AddParamRow("环形落射 · 右区", r.RingEnabled && r.RingRightEnabled ? $"{r.RingRight}%" : "关", r.RingEnabled && r.RingRightEnabled ? r.RingRight : 0, "#EA8322");
        AddPlainRow("曝光时间", $"{r.ExposureMicroseconds:0} µs");
        AddPlainRow("相机增益", $"{r.GainDb.ToString("0.0", CultureInfo.InvariantCulture)} dB");
        AddPlainRow("自动亮度", r.AutoBrightness ? "开启" : "关闭");
    }

    private void AddParamRow(string label, string valueText, int pct, string barHex)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

        var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = Hex("#475569") };
        var clampedPct = Math.Clamp(pct, 0, 100);
        var trackGrid = new Grid { Height = 7 };
        trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clampedPct, GridUnitType.Star) });
        trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100 - clampedPct), GridUnitType.Star) });
        if (clampedPct > 0)
        {
            var fill = new Border { Background = Hex(barHex), CornerRadius = new CornerRadius(3) };
            Grid.SetColumn(fill, 0);
            trackGrid.Children.Add(fill);
        }
        var track = new Border { Height = 7, Background = Hex("#DCE3EC"), CornerRadius = new CornerRadius(3), Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Child = trackGrid };
        var val = new TextBlock { Text = valueText, FontSize = 11, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), TextAlignment = TextAlignment.Right, Foreground = pct > 0 ? Hex("#111827") : Hex("#94A3B8") };

        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(track, 1);
        Grid.SetColumn(val, 2);
        row.Children.Add(lbl);
        row.Children.Add(track);
        row.Children.Add(val);
        _paramRows.Children.Add(row);
    }

    private void AddPlainRow(string label, string valueText)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 2) };
        var val = new TextBlock { Text = valueText, FontSize = 11, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F2937") };
        DockPanel.SetDock(val, Dock.Right);
        row.Children.Add(val);
        row.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Hex("#475569") });
        _paramRows.Children.Add(row);
    }

    private Grid BuildMiniSchematic()
    {
        var g = new Grid { Width = 122, Height = 96, HorizontalAlignment = HorizontalAlignment.Center };
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });

        Grid.SetRow(_lampTop, 0); Grid.SetColumn(_lampTop, 1);
        Grid.SetRow(_lampBottom, 2); Grid.SetColumn(_lampBottom, 1);
        Grid.SetRow(_lampLeft, 1); Grid.SetColumn(_lampLeft, 0);
        Grid.SetRow(_lampRight, 1); Grid.SetColumn(_lampRight, 2);
        Grid.SetRow(_lampCenter, 1); Grid.SetColumn(_lampCenter, 1);
        _lampCenter.HorizontalAlignment = HorizontalAlignment.Center;
        _lampCenter.VerticalAlignment = VerticalAlignment.Center;

        g.Children.Add(_lampTop);
        g.Children.Add(_lampBottom);
        g.Children.Add(_lampLeft);
        g.Children.Add(_lampRight);
        g.Children.Add(_lampCenter);
        return g;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedIndex >= 0 && _selectedIndex < _candidates.Count)
            SelectedRecipe = _candidates[_selectedIndex].Recipe.Clone();
        DialogResult = true;
    }

#if INCLUDE_VERIFICATION
    internal int CandidateCountForVerification => _candidates.Count;
    internal int BestIndexForVerification => _bestIndex;
    internal Task WaitSearchCompleteForVerificationAsync() => _searchTask ?? Task.CompletedTask;
    internal Task RestoreTaskForVerification => _restoreTask;
    internal IReadOnlyList<(string Mode, double Score, bool HasPreview)> CandidateSummariesForVerification =>
        _candidates.Select(c => (c.ModeName, c.Score, c.Preview is not null)).ToList();
    internal IlluminationRecipe SelectBestForVerification()
    {
        SelectCandidate(_bestIndex);
        SelectedRecipe = _candidates[_bestIndex].Recipe.Clone();
        return SelectedRecipe.Clone();
    }
#endif

    /// <summary>
    /// Computes an objective 0–100 edge-sharpness &amp; contrast score from a preview bitmap
    /// using downsampled grayscale Sobel gradient energy, luminance spread, and clipping penalty.
    /// </summary>
    public static double ComputeEdgeSharpnessScore(BitmapSource? bitmap)
    {
        if (bitmap is null || bitmap.PixelWidth < 4 || bitmap.PixelHeight < 4)
            return 0.0;

        BitmapSource src = bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

        var w = src.PixelWidth;
        var h = src.PixelHeight;
        var stride = w * 4;
        var pixels = new byte[stride * h];
        src.CopyPixels(pixels, stride, 0);

        // Downsample to at most ~240x180 for fast, noise-tolerant Sobel evaluation
        var stepX = Math.Max(1, w / 240);
        var stepY = Math.Max(1, h / 180);
        var dw = Math.Max(3, w / stepX);
        var dh = Math.Max(3, h / stepY);

        var gray = new double[dw * dh];
        var sumY = 0.0;
        var darkClipped = 0;
        var brightClipped = 0;

        for (var gy = 0; gy < dh; gy++)
        {
            var py = Math.Min(h - 1, gy * stepY);
            var rowOff = py * stride;
            var gRow = gy * dw;
            for (var gx = 0; gx < dw; gx++)
            {
                var px = Math.Min(w - 1, gx * stepX);
                var off = rowOff + px * 4;
                var b = pixels[off];
                var g = pixels[off + 1];
                var r = pixels[off + 2];
                var lum = 0.114 * b + 0.587 * g + 0.299 * r;
                gray[gRow + gx] = lum;
                sumY += lum;
                if (lum <= 4.0) darkClipped++;
                else if (lum >= 252.0) brightClipped++;
            }
        }

        var totalPx = dw * dh;
        var meanY = sumY / totalPx;
        var varSum = 0.0;
        for (var i = 0; i < totalPx; i++)
        {
            var d = gray[i] - meanY;
            varSum += d * d;
        }
        var contrastStd = Math.Sqrt(varSum / totalPx);

        // 3x3 Sobel gradient magnitude across interior pixels
        var interiorCount = (dw - 2) * (dh - 2);
        var grads = new double[interiorCount];
        var gi = 0;
        var sumGrad = 0.0;
        var strongEdgeSum = 0.0;
        var strongEdgeCount = 0;

        for (var y = 1; y < dh - 1; y++)
        {
            var r0 = (y - 1) * dw;
            var r1 = y * dw;
            var r2 = (y + 1) * dw;
            for (var x = 1; x < dw - 1; x++)
            {
                var gx = -gray[r0 + x - 1] + gray[r0 + x + 1]
                         - 2.0 * gray[r1 + x - 1] + 2.0 * gray[r1 + x + 1]
                         - gray[r2 + x - 1] + gray[r2 + x + 1];
                var gy = -gray[r0 + x - 1] - 2.0 * gray[r0 + x] - gray[r0 + x + 1]
                         + gray[r2 + x - 1] + 2.0 * gray[r2 + x] + gray[r2 + x + 1];
                var mag = Math.Sqrt(gx * gx + gy * gy) * 0.25; // normalized approx [0..360]
                grads[gi++] = mag;
                sumGrad += mag;
                if (mag >= 18.0)
                {
                    strongEdgeSum += mag;
                    strongEdgeCount++;
                }
            }
        }

        if (interiorCount == 0 || sumGrad <= 1e-6)
            return 0.0;

        // Top-10% edge gradient sharpness + global contrast + exposure balance
        Array.Sort(grads);
        var topStart = (int)(interiorCount * 0.90);
        var topSum = 0.0;
        var topN = Math.Max(1, interiorCount - topStart);
        for (var k = topStart; k < interiorCount; k++)
            topSum += grads[k];
        var topEdgeEnergy = topSum / topN;
        var strongMean = strongEdgeCount > 0 ? strongEdgeSum / strongEdgeCount : 0.0;

        var edgeComponent = 100.0 * (1.0 - Math.Exp(-topEdgeEnergy / 58.0));
        var strongComponent = 100.0 * (1.0 - Math.Exp(-strongMean / 62.0));
        var contrastComponent = 100.0 * (1.0 - Math.Exp(-contrastStd / 42.0));

        // Distinguish backlit bright background from total washout / underexposure:
        // Clean backlit silhouettes naturally have a high-luminance background (~40-85% white) with strong contrastStd.
        var darkRatio = (double)darkClipped / totalPx;
        var brightRatio = (double)brightClipped / totalPx;
        var clipFactor = 1.0;
        if (darkRatio > 0.78)
            clipFactor *= Math.Clamp(1.0 - (darkRatio - 0.78) * 1.8, 0.50, 1.0);
        if (brightRatio > 0.90)
            clipFactor *= Math.Clamp(1.0 - (brightRatio - 0.90) * 3.5, 0.45, 1.0);
        if (contrastStd < 12.0)
            clipFactor *= Math.Clamp(contrastStd / 12.0, 0.25, 1.0);

        var combined = (0.50 * edgeComponent + 0.25 * strongComponent + 0.25 * contrastComponent) * clipFactor;
        return Math.Round(Math.Clamp(combined, 0.0, 100.0), 1);
    }

    private static string FormatCompactSummary(IlluminationRecipe r)
    {
        var t = r.TransmittedEnabled ? $"透过 {r.TransmittedBrightness}%" : "透过 关";
        var c = r.CoaxialEnabled ? $"同轴 {r.CoaxialBrightness}%" : "同轴 关";
        var ring = r.RingEnabled
            ? $"环光 上{Val(r.RingTopEnabled, r.RingTop)}/下{Val(r.RingBottomEnabled, r.RingBottom)}/左{Val(r.RingLeftEnabled, r.RingLeft)}/右{Val(r.RingRightEnabled, r.RingRight)}"
            : "环光 关";
        return $"{t} · {c} · {ring}";
        static int Val(bool on, int v) => on ? v : 0;
    }

    private static Border MakeMiniLamp(string text) => new()
    {
        CornerRadius = new CornerRadius(3),
        BorderThickness = new Thickness(1),
        Margin = new Thickness(2),
        Child = new TextBlock
        {
            Text = text,
            Foreground = Brushes.White,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private static void PaintMiniLamp(Border lamp, bool on, int pct)
    {
        if (!on || pct <= 0)
        {
            lamp.Background = Hex("#2A303A");
            lamp.BorderBrush = Hex("#4B5563");
            return;
        }
        var alpha = (byte)Math.Clamp(75 + pct * 1.8, 75, 255);
        lamp.Background = new SolidColorBrush(Color.FromArgb(alpha, 245, 158, 11));
        lamp.BorderBrush = Hex("#FDE047");
    }
}
