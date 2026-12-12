using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.App.Controls;

namespace FlashMeasure.App;

public sealed class SampleWindow : Window
{
    public string SelectedSample { get; private set; } = "stamped-part";

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public SampleWindow()
    {
        var wa = SystemParameters.WorkArea;
        Title = UiStrings.L("载入工件示例", "Load Sample Workpiece");
        Width = Math.Min(540, wa.Width - 24);
        Height = Math.Min(490, wa.Height - 24);
        MinWidth = Math.Min(440, wa.Width - 24);
        MinHeight = Math.Min(260, wa.Height - 24);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        Icon = AppTheme.WindowIconImage;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border { Width = 4, Height = 15, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) },
                    new TextBlock { Text = UiStrings.L("选择本地工件示例程序", "Select Local Sample Program"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
                }
            }
        };
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 6, 12, 6) };
        var footDock = new DockPanel();
        var cancel = new Button { Content = UiStrings.L("取消", "Cancel"), IsCancel = true, Padding = new Thickness(14, 4, 14, 4) };
        DockPanel.SetDock(cancel, Dock.Right); footDock.Children.Add(cancel);
        footDock.Children.Add(new TextBlock { Text = UiStrings.L("载入仅打开程序与参考图，不自动执行测量；按 F5 试测。", "Loads program and reference image without measuring; press F5 to test."), Foreground = Hex("#525C68"), FontSize = 10.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        footer.Child = footDock; DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        var p = new StackPanel { Margin = new(12, 10, 12, 8) };
        outer.Children.Add(new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var catalog = new (string Icon, string ZhTitle, string EnTitle, string ZhDesc, string EnDesc, string Sample)[]
        {
            ("tool-circle-circle", "冲压件 · 双孔及孔中心距", "Stamped Part · Dual Holes & Pitch", "真实小型冲压件；含旋转图与另一张实拍图。", "Real stamped part with rotated & repositioned captures.", "stamped-part"),
            ("tool-line-line", "标准圆孔板 · 圆、平行边与距离", "Circle Plate · Circles, Edges & Distance", "本地标准圆孔板工件图；含真实重新摆放图。", "Local qualification plate with repositioned capture.", "local-fixtures/plate-ref"),
            ("tool-tangent-circle", "标准圆孔板 · 宽度、中心线及相切构造", "Circle Plate · Width, Centerline & Tangency", "复用真实定位，检查平均宽度、中心线与相切几何。", "Checks width, centerline, and tangent geometry.", "local-fixtures/plate-tools"),
            ("tool-pitch", "IC 引脚 · 直线节距", "IC Leads · Linear Pitch", "单极性真实边缘间距；固定位置扫描，未设公差。", "Unipolar real edge intervals; fixed scan.", "local-fixtures/leads-profile"),
            ("tool-pitch", "IC 引脚 · 逐段公差", "IC Leads · Per-Segment Pitch Tolerance", "均值合格且局部超差示例；支持 7 种节距图样。", "Passing average with local NG segment detection.", "local-fixtures/leads-pitch"),
        };

        var added = 0;
        foreach (var c in catalog)
        {
            var demoPath = Path.Combine(AppContext.BaseDirectory, "samples", c.Sample, "demo.fmprog");
            if (!File.Exists(demoPath)) continue;
            Add(p, c.Icon, UiStrings.L(c.ZhTitle, c.EnTitle), UiStrings.L(c.ZhDesc, c.EnDesc), c.Sample);
            added++;
        }
        if (added == 0)
        {
            p.Children.Add(new TextBlock
            {
                Text = UiStrings.L("当前安装目录未包含内置示例程序，请直接导入您的工件图像或连接相机拍摄。", "No built-in sample programs found. Import your own workpiece image or capture from camera."),
                Foreground = Hex("#525C68"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 16, 4, 4)
            });
        }
        else if (added == 1)
        {
            Height = Math.Min(260, wa.Height - 24);
        }
    }

    void Add(StackPanel p, string icon, string title, string description, string sample)
    {
        var b = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = InstrumentIcons.Create(icon, 26); ic.Margin = new Thickness(0, 0, 12, 0); row.Children.Add(ic);
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = Hex("#1F262E") });
        content.Children.Add(new TextBlock { Text = description, Foreground = Hex("#5B6573"), Margin = new(0, 3, 0, 0), FontSize = 11, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(content);
        b.Content = row;
        b.Click += (_, _) => { SelectedSample = sample; DialogResult = true; };
        p.Children.Add(b);
    }
}
