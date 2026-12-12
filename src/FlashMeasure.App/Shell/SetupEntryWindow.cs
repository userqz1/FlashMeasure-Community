using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.App.Controls;

namespace FlashMeasure.App;

public enum SetupEntryAction { Cancel, New, Browse, OpenRecent }

/// <summary>instrument layout spec Setup Entry modal: choose New, Edit (Thumbnail Browser), or Recent Files.</summary>
public sealed class SetupEntryWindow : Window
{
    private readonly ComboBox _recentCombo = new() { Height = 27, DisplayMemberPath = "Label" };
    private readonly Button _openRecentBtn = new() { Content = "打开最近文件", Padding = new Thickness(12, 4, 12, 4) };
    public SetupEntryAction Action { get; private set; } = SetupEntryAction.Cancel;
    public string? SelectedFilePath { get; private set; }

    private sealed record RecentItem(string Path, string Label);
    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public SetupEntryWindow(IEnumerable<string> recentPaths)
    {
        Title = "测量设定 — 选择开始方式";
        Width = 540; Height = 395; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#3A3E45") };
        Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(52, 168, 83), Color.FromRgb(39, 136, 65), 90),
            BorderBrush = Hex("#1F6F34"), BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 9, 14, 9)
        };
        topBar.Child = new TextBlock { Text = "测量设定数据", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#2F3339"), BorderBrush = Hex("#22252A"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8, 12, 8) };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(18, 5, 18, 5), HorizontalAlignment = HorizontalAlignment.Right };
        footer.Child = cancel;
        DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 12) };
        outer.Children.Add(body);

        body.Children.Add(MakeOptionRow("menu-setup", "新建", "新建空白测量设定程序，选择参考图后逐步建立测量项目与图样。", () =>
        {
            Action = SetupEntryAction.New;
            DialogResult = true;
        }));

        body.Children.Add(MakeOptionRow("folder", "编辑", "通过缩略图程序浏览器读取并修改已保存的测量设定文件 (.fmprog)。", () =>
        {
            Action = SetupEntryAction.Browse;
            DialogResult = true;
        }));

        // instrument layout spec: Recent Files Section
        var recentCard = new Border { Background = Hex("#474C55"), BorderBrush = Hex("#5C6370"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 4, 0, 0) };
        var rStack = new StackPanel();
        rStack.Children.Add(new TextBlock { Text = "最近使用的文件", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6) });
        var rGrid = new Grid();
        rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var existing = recentPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p) && p.EndsWith(".fmprog", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => new RecentItem(p, $"{Path.GetFileNameWithoutExtension(p)}  ({Path.GetDirectoryName(p)})"))
            .ToList();

        if (existing.Count > 0)
        {
            _recentCombo.ItemsSource = existing;
            _recentCombo.SelectedIndex = 0;
            _openRecentBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");
            _openRecentBtn.Click += (_, _) =>
            {
                if (_recentCombo.SelectedItem is RecentItem item)
                {
                    Action = SetupEntryAction.OpenRecent;
                    SelectedFilePath = item.Path;
                    DialogResult = true;
                }
            };
        }
        else
        {
            _recentCombo.ItemsSource = new[] { new RecentItem("", "（暂无最近打开或保存的 .fmprog 程序）") };
            _recentCombo.SelectedIndex = 0;
            _recentCombo.IsEnabled = false;
            _openRecentBtn.IsEnabled = false;
        }
        rGrid.Children.Add(_recentCombo);
        Grid.SetColumn(_openRecentBtn, 2); rGrid.Children.Add(_openRecentBtn);
        rStack.Children.Add(rGrid);
        recentCard.Child = rStack;
        body.Children.Add(recentCard);
    }

    private static Grid MakeOptionRow(string iconName, string title, string description, Action onClick)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ic = InstrumentIcons.Create(iconName, 24, InstrumentIcons.OrangeBright, Brushes.White);
        ic.Margin = new Thickness(0, 0, 12, 0);
        stack.Children.Add(ic);
        stack.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });

        var btn = new Button
        {
            Height = 56,
            Content = stack,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 0, 12, 0),
            Style = (Style)Application.Current.FindResource("DarkMeasureButton"),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        btn.Click += (_, _) => onClick();
        row.Children.Add(btn);

        var desc = new TextBlock
        {
            Text = description,
            FontSize = 11.5,
            Foreground = Hex("#D6DCE4"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            LineHeight = 18
        };
        Grid.SetColumn(desc, 2);
        row.Children.Add(desc);
        return row;
    }
}
