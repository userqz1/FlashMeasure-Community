using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FlashMeasure.App;

/// <summary>Illustrated visual workflow guide, mode cards, and interaction quick reference window.</summary>
public sealed class WorkflowHelpWindow : Window
{
    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    private static LinearGradientBrush Grad(string topHex, string bottomHex)
    {
        var g = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(topHex)!, (Color)ColorConverter.ConvertFromString(bottomHex)!, 90);
        g.Freeze();
        return g;
    }

    public WorkflowHelpWindow()
    {
        Title = "操作流程图文向导 — 闪测工作台";
        Width = 940; Height = 670; MinWidth = 820; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"), BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 9, 16, 9)
        };
        var hRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hRow.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 10, 0) });
        hRow.Children.Add(new TextBlock { Text = "操作流程图文向导", FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        hRow.Children.Add(new TextBlock { Text = "标准作业步骤图解 · 六大功能模式 · 进阶工具与快捷键速查", FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(12, 2, 0, 0) });
        topBar.Child = hRow;
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var footerDock = new DockPanel();
        var closeBtn = new Button { Content = "关闭", IsCancel = true, IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(20, 5, 20, 5) };
        DockPanel.SetDock(closeBtn, Dock.Right);
        footerDock.Children.Add(closeBtn);
        footerDock.Children.Add(new TextBlock
        {
            Text = "提示：测量设定保存为 .fmprog 后，可直接在连续测量、整合设定与统计分析中长期复用。",
            FontSize = 11, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Center
        });
        footer.Child = footerDock;
        DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        var tabs = new TabControl { Margin = new Thickness(12, 10, 12, 8) };
        outer.Children.Add(tabs);

        tabs.Items.Add(new TabItem { Header = "标准作业流程", Content = BuildFlowTab() });
        tabs.Items.Add(new TabItem { Header = "各功能模式说明", Content = BuildModesTab() });
        tabs.Items.Add(new TabItem { Header = "快捷键与交互速查", Content = BuildShortcutsTab() });
        Loaded += (_, _) => { if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this); };
    }

    // =========================================================================
    // Tab 1: Illustrated 4-Step Standard Workflow
    // =========================================================================
    private static UIElement BuildFlowTab()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Margin = new Thickness(10) };

        // 4-step horizontal illustrated pipeline with arrows
        var pipelineGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        for (var i = 0; i < 7; i++)
            pipelineGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });

        var steps = new (string Num, string Title, string Accent, string IconKind, string[] Bullets)[]
        {
            ("1", "放件 / 载图与标定", "#2C7FD0", "step-stage", [
                "放置待测工件或导入高清晰度参考图",
                "调节背光 / 环形照明与曝光至边缘锐利",
                "载入标定文件 (.fmcal) 输出物理毫米尺寸"
            ]),
            ("2", "框选要素与公差设定", "#2E9B4B", "step-feature", [
                "添加直线、圆、圆弧、宽度、节距及形位公差",
                "建立距离、角度、辅助线与自定义运算公式",
                "配置名义值、上下偏差及 ISO 2768 通用公差"
            ]),
            ("3", "注册图样与基准坐标", "#D97706", "step-template", [
                "悬停工件自动吸附或拖拽框选，实时预览绿色模板边缘",
                "建立工件基准坐标系 (X / Y / θ) 实现坐标对齐",
                "按 F5 试测验证并保存为 .fmprog 程序包"
            ]),
            ("4", "连续测量与 SPC 报告", "#6D4AA8", "step-spc", [
                "在连续测量模式打开 .fmprog 或整合方案",
                "自动定位输出大字公差条列表与绿/黄/红综合判定",
                "导出 HTML/Excel/Q-DAS 报告并进行 Cp/Cpk 分析"
            ])
        };

        for (var idx = 0; idx < steps.Length; idx++)
        {
            var s = steps[idx];
            var card = BuildWorkflowStepCard(s.Num, s.Title, s.Accent, s.IconKind, s.Bullets);
            Grid.SetColumn(card, idx * 2);
            pipelineGrid.Children.Add(card);

            if (idx < steps.Length - 1)
            {
                var arrow = new TextBlock
                {
                    Text = "➔",
                    FontSize = 18,
                    FontWeight = FontWeights.Bold,
                    Foreground = Hex("#8C98A9"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0)
                };
                Grid.SetColumn(arrow, idx * 2 + 1);
                pipelineGrid.Children.Add(arrow);
            }
        }
        stack.Children.Add(pipelineGrid);

        // Two-column operational checklist below pipeline
        var detailGrid = new Grid();
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition());
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition());

        var setupBox = BuildQuickChecklist(
            "测量设定作业要点（绿色工作区）",
            "#2E9B4B",
            [
                "先完成标定与照明调节，再绘制搜边框，确保边界对比度稳定。",
                "对重复多孔件使用「阵列复制」，对复杂轮廓可启用「CAD 叠合指南」。",
                "遇到未测出时点击「测量诊断」检查边缘采样点与灰度剖面阈值。",
                "通过「概括编辑」集中校对公差上下限，确认无误后保存 .fmprog。"
            ]);
        Grid.SetColumn(setupBox, 0);
        detailGrid.Children.Add(setupBox);

        var runBox = BuildQuickChecklist(
            "连续测量作业要点（蓝色工作区）",
            "#2C7FD0",
            [
                "打开已保存的 .fmprog、.fmint 整合方案或 .fmrec 自动切换方案。",
                "填写批号、串行计数器（测量后自动递增）与担当者，支持扫码切换程序。",
                "支持一图多工件自动检出、按误差排序、异常告警提示音及写入前确认。",
                "所有确认结果自动归档至本机记录库，供统计分析与检验报告随时调取。"
            ]);
        Grid.SetColumn(runBox, 2);
        detailGrid.Children.Add(runBox);

        stack.Children.Add(detailGrid);
        scroll.Content = stack;
        return scroll;
    }

    private static Border BuildWorkflowStepCard(string num, string title, string accentHex, string iconKind, string[] bullets)
    {
        var outer = new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#BFC8D4"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4)
        };
        var s = new StackPanel();

        // Top colored header strip
        var hdr = new Border
        {
            Background = Hex(accentHex),
            CornerRadius = new CornerRadius(3, 3, 0, 0),
            Padding = new Thickness(8, 6, 8, 6)
        };
        var hRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hRow.Children.Add(new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
            Background = Brushes.White, Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock { Text = num, FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Hex(accentHex), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        hRow.Children.Add(new TextBlock { Text = title, FontSize = 11.8, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        hdr.Child = hRow;
        s.Children.Add(hdr);

        // Mini vector illustration canvas
        var illusHost = new Border
        {
            Background = Hex("#151A22"),
            BorderBrush = Hex("#CBD5E1"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Height = 86,
            Child = BuildVectorIllustration(iconKind, accentHex)
        };
        s.Children.Add(illusHost);

        // Bullet points
        var body = new StackPanel { Margin = new Thickness(9, 8, 9, 9) };
        foreach (var b in bullets)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var dot = new TextBlock { Text = "•", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Hex(accentHex), Margin = new Thickness(0, 0, 5, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(new TextBlock { Text = b, FontSize = 10.5, Foreground = Hex("#3A4552"), TextWrapping = TextWrapping.Wrap, LineHeight = 15.5 });
            body.Children.Add(row);
        }
        s.Children.Add(body);
        outer.Child = s;
        return outer;
    }

    private static Border BuildQuickChecklist(string header, string accentHex, string[] items)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#BFC8D4"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(11, 9, 11, 9)
        };
        var s = new StackPanel();
        var hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        hdr.Children.Add(new Border { Width = 4, Height = 14, Background = Hex(accentHex), Margin = new Thickness(0, 0, 7, 0) });
        hdr.Children.Add(new TextBlock { Text = header, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E") });
        s.Children.Add(hdr);
        foreach (var item in items)
        {
            var r = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var mark = new TextBlock { Text = "✓", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Hex(accentHex), Margin = new Thickness(0, 0, 6, 0) };
            DockPanel.SetDock(mark, Dock.Left);
            r.Children.Add(mark);
            r.Children.Add(new TextBlock { Text = item, FontSize = 10.8, Foreground = Hex("#45505E"), TextWrapping = TextWrapping.Wrap, LineHeight = 16.5 });
            s.Children.Add(r);
        }
        card.Child = s;
        return card;
    }

    // =========================================================================
    // Tab 2: 6 Color-Coded Mode Cards + Newly Aligned Tools Overview
    // =========================================================================
    private static UIElement BuildModesTab()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Margin = new Thickness(10) };

        stack.Children.Add(SectionHeading("六大核心工作模式", "#2C7FD0"));

        var modeGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 10) };
        modeGrid.Children.Add(BuildModeCard(
            "连续测量", "蓝 · 批量产线全检", "#3388DC", "#226BB8", "mode-run",
            "加载已保存的 .fmprog、.fmint 或 .fmrec 方案，支持单张/批量/热目录连续自动定位与判定，提供大字公差条列表、批号串行计数递增与自动存档。"));
        modeGrid.Children.Add(BuildModeCard(
            "测量设定", "绿 · 测量编程与示教", "#34A853", "#278841", "mode-setup",
            "完整二维计量编程环境：导入参考图与标定、智能吸附绘制要素与辅助构造、配置形位公差/公式、实时绿线预览注册定位图样与照明配方，保存为可复用程序包。"));
        modeGrid.Children.Add(BuildModeCard(
            "单品测量", "紫 · 免建程序即测即出", "#A258CC", "#843EB0", "mode-single",
            "无需预先保存程序或注册定位图样，导入单张工件图后现场标定设项并测量，一键预览并导出 HTML / XPS / Excel / Q-DAS 单品检验报告。"));
        modeGrid.Children.Add(BuildModeCard(
            "自动测量", "紫灰 · 智能轮廓一键识别", "#7E6FA3", "#5E5080", "mode-auto",
            "拖动红色测量框自动提取轮廓，一键批量输出宽度、高度差、孔外径、真圆度、孔距、R 弧与夹角，支持导出单品报告或直接转换为测量设定程序。"));
        modeGrid.Children.Add(BuildModeCard(
            "统计 · 分析", "橙 · SPC 过程能力分析", "#EA8322", "#C96A14", "mode-stats",
            "只读抽取生产记录，按程序、机体识别名、批号、担当者与日期筛选；实时计算均值、标准差、Cp/Cpk，生成趋势图、直方图与 Excel/Q-DAS 统计报表。"));
        modeGrid.Children.Add(BuildModeCard(
            "整合设定", "深蓝 · 结合测量与自动切换", "#1E4D7B", "#143558", "mode-integration",
            "统一管理「结合测量设定 (.fmint)」（最多 9 份程序串行、跨程序公式与 AND/OR 判定）与「自动切换设定 (.fmrec)」（多模板混料自动识别切换）。"));
        stack.Children.Add(modeGrid);

        stack.Children.Add(SectionHeading("进阶检测与工程工具速览", "#EA8322"));

        var toolsGrid = new UniformGrid { Columns = 3 };
        toolsGrid.Children.Add(BuildToolMiniCard("阵列复制", "tool-array", "#2C7FD0", "按矩形或圆周阵列批量复制测量项，快速完成多孔/多槽工件编程。"));
        toolsGrid.Children.Add(BuildToolMiniCard("测量诊断", "tool-diag", "#2E9B4B", "显示边缘采样点、剔除离群点与灰度梯度剖面，快速定位边缘检测异常。"));
        toolsGrid.Children.Add(BuildToolMiniCard("毛边检查", "tool-burr", "#DC2626", "沿要素边缘自动排查超出设定阈值的毛刺与缺口偏差点并高亮标记。"));
        toolsGrid.Children.Add(BuildToolMiniCard("CAD 叠合指南", "tool-cad", "#7C3AED", "导入 DXF 图纸与影像缩放/旋转配准叠合，直观比对理论轮廓与放件引导。"));
        toolsGrid.Children.Add(BuildToolMiniCard("最佳照明搜索", "tool-light", "#D97706", "结合角度引导预设与多通道对比度搜索，快速锁定最佳背光/环形/同轴配方。"));
        toolsGrid.Children.Add(BuildToolMiniCard("程序二维码", "tool-qr", "#0F766E", "生成或扫码读取测量程序二维码，实现工单防错调取与批号信息自动填入。"));
        stack.Children.Add(toolsGrid);

        scroll.Content = stack;
        return scroll;
    }

    private static StackPanel SectionHeading(string text, string accentHex)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 7) };
        p.Children.Add(new Border { Width = 4, Height = 15, Background = Hex(accentHex), Margin = new Thickness(0, 0, 8, 0) });
        p.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E") });
        return p;
    }

    private static Border BuildModeCard(string title, string badge, string topHex, string bottomHex, string iconKind, string desc)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#BFC8D4"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(4)
        };
        var s = new StackPanel();
        var banner = new Border
        {
            Background = Grad(topHex, bottomHex),
            CornerRadius = new CornerRadius(2, 2, 0, 0),
            Padding = new Thickness(10, 5, 10, 5)
        };
        var bDock = new DockPanel();
        var tag = new Border
        {
            Background = Hex("#33FFFFFF"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 1, 7, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = badge, FontSize = 10, Foreground = Brushes.White }
        };
        DockPanel.SetDock(tag, Dock.Right);
        bDock.Children.Add(tag);
        bDock.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        banner.Child = bDock;
        s.Children.Add(banner);

        var bodyGrid = new Grid { Margin = new Thickness(9, 8, 9, 8) };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBox = new Border
        {
            Width = 58, Height = 52, CornerRadius = new CornerRadius(3),
            Background = Hex("#161B23"), BorderBrush = Hex("#CBD5E1"), BorderThickness = new Thickness(1),
            Child = BuildVectorIllustration(iconKind, topHex)
        };
        Grid.SetColumn(iconBox, 0);
        bodyGrid.Children.Add(iconBox);

        var tb = new TextBlock { Text = desc, FontSize = 10.8, Foreground = Hex("#3D4856"), TextWrapping = TextWrapping.Wrap, LineHeight = 16.5, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tb, 2);
        bodyGrid.Children.Add(tb);

        s.Children.Add(bodyGrid);
        card.Child = s;
        return card;
    }

    private static Border BuildToolMiniCard(string title, string iconKind, string accentHex, string desc)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#C6CFD9"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(4)
        };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconTile = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(4),
            Background = Hex("#181D26"), VerticalAlignment = VerticalAlignment.Top,
            Child = BuildVectorIllustration(iconKind, accentHex)
        };
        Grid.SetColumn(iconTile, 0);
        g.Children.Add(iconTile);

        var txt = new StackPanel();
        txt.Children.Add(new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E"), Margin = new Thickness(0, 0, 0, 2) });
        txt.Children.Add(new TextBlock { Text = desc, FontSize = 10.2, Foreground = Hex("#525E6D"), TextWrapping = TextWrapping.Wrap, LineHeight = 15 });
        Grid.SetColumn(txt, 2);
        g.Children.Add(txt);

        card.Child = g;
        return card;
    }

    // =========================================================================
    // Tab 3: Clean Two-Column Shortcut & Mouse Interaction Reference Table
    // =========================================================================
    private static UIElement BuildShortcutsTab()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Margin = new Thickness(10) };

        var twoCol = new Grid();
        twoCol.ColumnDefinitions.Add(new ColumnDefinition());
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        twoCol.ColumnDefinitions.Add(new ColumnDefinition());

        var keysCard = BuildRefTableCard("键盘快捷键速查", "#2C7FD0", [
            ("F5", "执行测量 / 连续测量进入下一步"),
            ("Ctrl + N", "新建空白测量设定程序"),
            ("Ctrl + O / S", "打开程序缩略图浏览器 / 保存测量程序"),
            ("Ctrl + Z / Y", "撤销 / 重做设定修改（支持 40 步历史）"),
            ("Ctrl + C / V / D", "复制 / 粘贴 / 创建选中测量项副本"),
            ("Delete", "删除选中项目（支持成对组合级联清理）"),
            ("Shift", "绘制直线时按住锁定 45° 正交方向"),
            ("Home", "图像自动适应窗口显示全视野"),
            ("M / G", "切换 4× 局部放大镜 / 切换参考坐标网格"),
            ("Esc", "取消当前绘制工具、撤回顶点数或退出平移")
        ]);
        Grid.SetColumn(keysCard, 0);
        twoCol.Children.Add(keysCard);

        var mouseCard = BuildRefTableCard("画布鼠标与绘图交互速查", "#2E9B4B", [
            ("智能悬停自动吸附", "画直线/圆/圆弧/注册图样时，鼠标靠近边缘或工件自动高亮预览，单击即确认；按住 Alt 临时切手动。"),
            ("2 点 / 3 点与自由拖拽", "直边支持 2 点/拖拽（Shift 锁 45°），圆与圆弧支持 3 点/拖半径，注册图样拖拽实时预览绿色边缘。"),
            ("高亮粉红搜索框调宽", "选中要素后直接拖动粉红虚线框边调整搜索半宽，或拖蓝框句柄微调起止点与圆弧角度。"),
            ("放大镜 / 网格 / 饱和视图", "支持 4× 放大镜 (M)、参考坐标网格 (G) 及过曝饱和像素高亮，精准微调搜边框。"),
            ("滚轮缩放 & 中键/空格平移", "滚轮以光标为中心缩放；中键或按住空格+左键拖拽平移，中键双击一键适应窗口。"),
            ("拖放文件快速载入", "直接将工件图像 (.png/.bmp/.jpg/.tif)、.fmprog/.fmint/.fmrec 程序或 .fmcal 标定文件拖入窗口。")
        ]);
        Grid.SetColumn(mouseCard, 2);
        twoCol.Children.Add(mouseCard);

        stack.Children.Add(twoCol);

        // Concise measurement accuracy & unit note
        var noteCard = new Border
        {
            Background = Hex("#F5F7FA"),
            BorderBrush = Hex("#C2CBD6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 10, 0, 0),
            Child = new TextBlock
            {
                Text = "单位与数据说明：导入有效实物标定 (.fmcal) 后输出毫米 (mm) 物理尺寸；未标定时保持像素 (px) 显示。显示小数位数仅影响画面格式，CSV / JSON 与统计计算均完整保留双精度浮点值。",
                FontSize = 10.8,
                Foreground = Hex("#475569"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17
            }
        };
        stack.Children.Add(noteCard);

        scroll.Content = stack;
        return scroll;
    }

    private static Border BuildRefTableCard(string title, string accentHex, (string Key, string Desc)[] rows)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#BFC8D4"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3)
        };
        var s = new StackPanel();
        var hdr = new Border
        {
            Background = Hex("#EDF1F6"),
            BorderBrush = Hex("#CBD5E1"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 7, 10, 7)
        };
        var hStack = new StackPanel { Orientation = Orientation.Horizontal };
        hStack.Children.Add(new Border { Width = 4, Height = 14, Background = Hex(accentHex), Margin = new Thickness(0, 0, 7, 0) });
        hStack.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E") });
        hdr.Child = hStack;
        s.Children.Add(hdr);

        for (var i = 0; i < rows.Length; i++)
        {
            var (key, desc) = rows[i];
            var rowBorder = new Border
            {
                Background = i % 2 == 0 ? Brushes.White : Hex("#F8FAFC"),
                BorderBrush = Hex("#E5EAF0"),
                BorderThickness = new Thickness(0, 0, 0, i < rows.Length - 1 ? 1 : 0),
                Padding = new Thickness(9, 6, 9, 6)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var keyBadge = new Border
            {
                Background = Hex("#EFF4FA"),
                BorderBrush = Hex("#C6D5E6"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = key,
                    FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Hex("#1E3A5F")
                }
            };
            Grid.SetColumn(keyBadge, 0);
            g.Children.Add(keyBadge);

            var descTb = new TextBlock
            {
                Text = desc,
                FontSize = 10.8,
                Foreground = Hex("#3A4552"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                LineHeight = 16
            };
            Grid.SetColumn(descTb, 2);
            g.Children.Add(descTb);

            rowBorder.Child = g;
            s.Children.Add(rowBorder);
        }

        card.Child = s;
        return card;
    }

    // =========================================================================
    // Pure WPF Vector Canvas / Path Mini-Illustrations
    // =========================================================================
    private static Viewbox BuildVectorIllustration(string kind, string accentHex)
    {
        var c = new Canvas { Width = 96, Height = 64 };
        var accent = Hex(accentHex);
        var bright = Hex("#E2E8F0");
        var dim = Hex("#475569");
        var green = Hex("#22C55E");
        var orange = Hex("#F59E0B");
        var cyan = Hex("#38BDF8");

        switch (kind)
        {
            case "step-stage":
                // Calibration grid + optical workpiece plate + crosshair
                AddRect(c, 10, 8, 76, 48, dim, 1.2, Hex("#1E293B"));
                for (var x = 22; x <= 74; x += 13) AddLine(c, x, 10, x, 54, Hex("#334155"), 0.8);
                for (var y = 18; y <= 46; y += 14) AddLine(c, 12, y, 84, y, Hex("#334155"), 0.8);
                AddRect(c, 28, 17, 40, 30, cyan, 1.8, Hex("#2238BDF8"));
                AddEllipse(c, 48, 32, 8, 8, accent, 1.8);
                AddLine(c, 42, 32, 54, 32, orange, 1.3);
                AddLine(c, 48, 26, 48, 38, orange, 1.3);
                break;

            case "step-feature":
                // Workpiece with fitted circle + edge line + dimension callout + tolerance bar
                AddRect(c, 12, 12, 52, 40, dim, 1.2, Hex("#1F2937"));
                AddLine(c, 16, 16, 16, 48, green, 2.2);
                AddEllipse(c, 44, 32, 12, 12, green, 2.0);
                AddLine(c, 16, 32, 44, 32, orange, 1.6, dashed: true);
                AddPath(c, "M16,32 L21,29 M16,32 L21,35 M44,32 L39,29 M44,32 L39,35", orange, 1.5);
                // Tolerance bar on right
                AddRect(c, 70, 14, 16, 36, dim, 1.0, Hex("#0F172A"));
                AddRect(c, 73, 24, 10, 16, green, 0, Hex("#AA22C55E"));
                AddLine(c, 71, 30, 85, 30, Brushes.White, 1.8);
                break;

            case "step-template":
                // Template search frame + X/Y datum axes
                AddRect(c, 16, 12, 50, 40, orange, 1.8, Hex("#22F59E0B"), dashed: true);
                AddPath(c, "M24,44 V20 H54 L58,28 V44 Z", bright, 1.8);
                AddEllipse(c, 39, 32, 5.5, 5.5, cyan, 1.6);
                // Datum axes
                AddLine(c, 24, 44, 82, 44, green, 2.0);
                AddPath(c, "M77,40 L83,44 L77,48", green, 1.8);
                AddLine(c, 24, 44, 24, 6, cyan, 2.0);
                AddPath(c, "M20,11 L24,5 L28,11", cyan, 1.8);
                break;

            case "step-spc":
                // OK badge + SPC trend line + histogram bars
                AddRect(c, 8, 9, 26, 15, green, 1.5, Hex("#14532D"));
                AddPath(c, "M14,16.5 L18.5,21 L28,12", green, 2.0);
                AddRect(c, 8, 29, 80, 27, dim, 1.1, Hex("#0F172A"));
                AddLine(c, 10, 35, 86, 35, Hex("#EF4444"), 1.0, dashed: true);
                AddLine(c, 10, 50, 86, 50, Hex("#EF4444"), 1.0, dashed: true);
                AddPath(c, "M13,44 L25,38 L37,43 L49,37 L61,41 L73,39 L83,42", cyan, 2.0);
                AddRect(c, 42, 13, 8, 11, accent, 0, accent);
                AddRect(c, 53, 8, 8, 16, accent, 0, accent);
                AddRect(c, 64, 11, 8, 13, accent, 0, accent);
                AddRect(c, 75, 16, 8, 8, accent, 0, accent);
                break;

            case "mode-run":
                AddPath(c, "M12,12 V52 H84", accent, 2.4);
                AddRect(c, 24, 14, 34, 28, cyan, 1.8, Hex("#2238BDF8"));
                AddPath(c, "M33,28 L39,34 L50,21", green, 2.5);
                AddRect(c, 64, 16, 18, 8, green, 0, green);
                AddRect(c, 64, 28, 18, 6, dim, 0, dim);
                AddRect(c, 64, 38, 14, 6, dim, 0, dim);
                break;

            case "mode-setup":
                AddPath(c, "M12,12 V52 H84", accent, 2.4);
                AddEllipse(c, 48, 30, 14, 14, accent, 2.4);
                AddEllipse(c, 48, 30, 5, 5, bright, 1.8);
                AddLine(c, 48, 10, 48, 16, orange, 2.2);
                AddLine(c, 48, 44, 48, 50, orange, 2.2);
                AddLine(c, 28, 30, 34, 30, orange, 2.2);
                AddLine(c, 62, 30, 68, 30, orange, 2.2);
                break;

            case "mode-single":
                AddRect(c, 14, 10, 38, 44, accent, 2.0, Hex("#22A258CC"));
                AddLine(c, 20, 22, 46, 22, bright, 1.6);
                AddLine(c, 20, 32, 46, 32, green, 1.8);
                AddLine(c, 20, 42, 38, 42, bright, 1.6);
                AddEllipse(c, 68, 32, 14, 14, orange, 2.0);
                AddLine(c, 58, 32, 78, 32, orange, 1.5, dashed: true);
                break;

            case "mode-auto":
                AddRect(c, 14, 10, 68, 44, Hex("#EF4444"), 1.8, Hex("#18EF4444"), dashed: true);
                AddEllipse(c, 34, 32, 10, 10, green, 2.0);
                AddEllipse(c, 62, 32, 10, 10, green, 2.0);
                AddLine(c, 34, 32, 62, 32, cyan, 1.8);
                AddPath(c, "M76,10 L78,15 L83,17 L78,19 L76,24 L74,19 L69,17 L74,15 Z", orange, 0, orange);
                break;

            case "mode-stats":
                AddPath(c, "M12,10 V52 H86", bright, 1.8);
                AddLine(c, 14, 20, 84, 20, Hex("#EF4444"), 1.1, dashed: true);
                AddLine(c, 14, 44, 84, 44, Hex("#EF4444"), 1.1, dashed: true);
                AddPath(c, "M16,38 L30,26 L44,35 L58,22 L72,30 L82,25", accent, 2.6);
                AddEllipse(c, 30, 26, 2.8, 2.8, orange, 0, orange);
                AddEllipse(c, 58, 22, 2.8, 2.8, orange, 0, orange);
                break;

            case "mode-integration":
                AddRect(c, 10, 10, 22, 16, cyan, 1.8, Hex("#2238BDF8"));
                AddRect(c, 10, 38, 22, 16, green, 1.8, Hex("#2222C55E"));
                AddRect(c, 62, 24, 24, 18, orange, 2.0, Hex("#33F59E0B"));
                AddPath(c, "M32,18 H47 V33 H62", bright, 1.8);
                AddPath(c, "M32,46 H47 V33", bright, 1.8);
                break;

            case "tool-array":
                for (var r = 0; r < 2; r++)
                    for (var col = 0; col < 3; col++)
                        AddEllipse(c, 22 + col * 26, 20 + r * 24, 8, 8, r == 0 && col == 0 ? orange : accent, 2.2);
                break;

            case "tool-diag":
                AddPath(c, "M10,48 Q28,46 42,16 Q56,42 86,44", cyan, 2.4);
                AddLine(c, 10, 32, 86, 32, orange, 1.4, dashed: true);
                AddEllipse(c, 42, 16, 3.5, 3.5, green, 0, green);
                break;

            case "tool-burr":
                AddPath(c, "M10,40 H36 L44,18 L52,40 H86", bright, 2.4);
                AddEllipse(c, 44, 18, 9, 9, Hex("#EF4444"), 2.0, Hex("#33EF4444"));
                break;

            case "tool-cad":
                AddPath(c, "M16,48 V16 H62 L78,30 V48 Z", accent, 2.2, dashed: true);
                AddPath(c, "M20,44 V20 H59 L73,32 V44 Z", cyan, 1.8);
                break;

            case "tool-light":
                AddEllipse(c, 48, 32, 16, 16, orange, 2.4, Hex("#33F59E0B"));
                AddPath(c, "M48,6 V12 M48,52 V58 M22,32 H28 M68,32 H74 M29,13 L34,18 M62,46 L67,51 M67,13 L62,18 M34,46 L29,51", orange, 2.2);
                break;

            case "tool-qr":
                AddRect(c, 16, 10, 20, 20, bright, 2.4);
                AddRect(c, 22, 16, 8, 8, accent, 0, accent);
                AddRect(c, 60, 10, 20, 20, bright, 2.4);
                AddRect(c, 66, 16, 8, 8, accent, 0, accent);
                AddRect(c, 16, 36, 20, 20, bright, 2.4);
                AddRect(c, 22, 42, 8, 8, accent, 0, accent);
                AddRect(c, 58, 38, 10, 10, cyan, 0, cyan);
                AddRect(c, 72, 46, 8, 8, orange, 0, orange);
                break;
        }

        return new Viewbox { Child = c, Stretch = Stretch.Uniform, Margin = new Thickness(4) };
    }

    private static void AddLine(Canvas c, double x1, double y1, double x2, double y2, Brush stroke, double thickness, bool dashed = false)
    {
        var l = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = stroke, StrokeThickness = thickness };
        if (dashed) l.StrokeDashArray = new DoubleCollection { 3, 2 };
        c.Children.Add(l);
    }

    private static void AddRect(Canvas c, double x, double y, double w, double h, Brush stroke, double thickness, Brush? fill = null, bool dashed = false)
    {
        var r = new Rectangle { Width = w, Height = h, Stroke = stroke, StrokeThickness = thickness, Fill = fill ?? Brushes.Transparent };
        if (dashed) r.StrokeDashArray = new DoubleCollection { 3, 2 };
        Canvas.SetLeft(r, x);
        Canvas.SetTop(r, y);
        c.Children.Add(r);
    }

    private static void AddEllipse(Canvas c, double cx, double cy, double rx, double ry, Brush stroke, double thickness, Brush? fill = null)
    {
        var e = new Ellipse { Width = rx * 2, Height = ry * 2, Stroke = stroke, StrokeThickness = thickness, Fill = fill ?? Brushes.Transparent };
        Canvas.SetLeft(e, cx - rx);
        Canvas.SetTop(e, cy - ry);
        c.Children.Add(e);
    }

    private static void AddPath(Canvas c, string data, Brush stroke, double thickness, Brush? fill = null, bool dashed = false)
    {
        var p = new Path
        {
            Data = Geometry.Parse(data),
            Stroke = stroke,
            StrokeThickness = thickness,
            Fill = fill ?? Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        if (dashed) p.StrokeDashArray = new DoubleCollection { 3, 2 };
        c.Children.Add(p);
    }
}
