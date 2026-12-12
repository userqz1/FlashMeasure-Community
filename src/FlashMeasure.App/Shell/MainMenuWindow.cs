using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public sealed class MainMenuWindow : Window
{
    private static SolidColorBrush Brush(string hex) => AppTheme.Solid(hex);
    private TextBlock? _topUserMeta;

    public MainMenuWindow()
    {
        Width = 1040;
        Height = 650;
        MinWidth = 920;
        MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = AppTheme.WindowIconImage;
        BuildLayout();
        AppTheme.ThemeChanged += OnThemeChanged;
        UiStrings.LanguageChanged += OnThemeChanged;
        Closed += (_, _) => { AppTheme.ThemeChanged -= OnThemeChanged; UiStrings.LanguageChanged -= OnThemeChanged; };
    }

    private void OnThemeChanged() => BuildLayout();

    internal void RefreshThemeAndLanguage() => BuildLayout();

    private void BuildLayout()
    {
        var p = AppTheme.Current;
        var appTitle = UiStrings.IsEnglish && AppTheme.BrandChineseTitle == "闪测工作台" ? AppTheme.BrandName : AppTheme.BrandChineseTitle;
        Title = $"{appTitle} — {UiStrings.T("menu.title")}";

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        Content = root;

        // 1. Top Instrument Header Bar (dynamically themed & branded)
        var topBar = new Border
        {
            Background = AppTheme.Grad(p.ChromeTop, p.ChromeBottom),
            BorderBrush = Brush(p.ChromeBorder),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 0, 18, 0)
        };
        var topDock = new DockPanel { LastChildFill = false };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new Border
        {
            Background = p.Key == "industrial-classic" ? Brush("#D92D27") : Brush(p.BrandHighlight),
            Width = 7,
            Height = 18,
            CornerRadius = new CornerRadius(p.Key == "industrial-classic" ? 1 : 3),
            Margin = new Thickness(0, 0, 9, 0)
        });
        brand.Children.Add(new TextBlock
        {
            Text = AppTheme.BrandName,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI")
        });
        if (!UiStrings.IsEnglish || AppTheme.BrandChineseTitle != "闪测工作台")
        {
            brand.Children.Add(new TextBlock
            {
                Text = AppTheme.BrandChineseTitle,
                FontSize = 13,
                Foreground = Brush("#C2C8D0"),
                Margin = new Thickness(12, 1, 0, 0)
            });
        }
        DockPanel.SetDock(brand, Dock.Left);
        topDock.Children.Add(brand);

        var rightMeta = new TextBlock
        {
            FontSize = 11,
            Foreground = Brush("#97A3B4"),
            VerticalAlignment = VerticalAlignment.Center
        };
        _topUserMeta = rightMeta;
        RefreshTopMeta();
        DockPanel.SetDock(rightMeta, Dock.Right);
        topDock.Children.Add(rightMeta);
        topBar.Child = topDock;
        root.Children.Add(topBar);

        // 2. Hero Canvas (brushed silver for instrument Classic; clean slate for Modern Light; deep optical carbon for Dark)
        var heroBg = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0.15, 1)
        };
        heroBg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p.HeroTop)!, 0.0));
        heroBg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p.HeroMid)!, 0.52));
        heroBg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p.HeroBottom)!, 1.0));
        heroBg.Freeze();

        var hero = new Grid { Background = heroBg };
        Grid.SetRow(hero, 1);
        root.Children.Add(hero);

        var instrumentArt = BuildInstrumentSilhouette(p);
        instrumentArt.HorizontalAlignment = HorizontalAlignment.Right;
        instrumentArt.VerticalAlignment = VerticalAlignment.Stretch;
        instrumentArt.IsHitTestVisible = false;
        hero.Children.Add(instrumentArt);

        var contentGrid = new Grid { Margin = new Thickness(44, 32, 44, 26) };
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(560) });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hero.Children.Add(contentGrid);

        var leftCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        contentGrid.Children.Add(leftCol);

        // Row 1: Primary Hero Tiles (连续测量 | 测量设定)
        var row1 = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        row1.ColumnDefinitions.Add(new ColumnDefinition());
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row1.ColumnDefinitions.Add(new ColumnDefinition());
        var primaryFont = UiStrings.IsEnglish ? 17.5 : 22.0;
        var secondaryFont = UiStrings.IsEnglish ? 14.5 : 17.0;
        var btnContinuous = CreateMenuTile(p, "menu-continuous", UiStrings.T("menu.continuous"), null, 98, primaryFont, 40, (_, _) => OpenWorkspace(true));
        var btnSetup = CreateMenuTile(p, "menu-setup", UiStrings.T("menu.setup"), null, 98, primaryFont, 40, (_, _) => OpenSetupInteractive());
        Grid.SetColumn(btnContinuous, 0);
        Grid.SetColumn(btnSetup, 2);
        row1.Children.Add(btnContinuous);
        row1.Children.Add(btnSetup);
        leftCol.Children.Add(row1);

        // Row 2: Secondary Tiles (1-to-1 instrument layout spec: 统计·分析 | 帮助; 测量记录集成在统计·分析内)
        var row2 = new Grid { Margin = new Thickness(0, 0, 0, 24) };
        row2.ColumnDefinitions.Add(new ColumnDefinition());
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row2.ColumnDefinitions.Add(new ColumnDefinition());
        var btnStats = CreateMenuTile(p, "menu-stats", UiStrings.T("menu.stats"), null, 74, secondaryFont, 30,
            (_, _) => new StatisticsWindow(System.IO.Path.Combine(LocalSettingsStore.Load().DataDirectory, "records")) { Owner = this }.ShowDialog());
        var btnHelp = CreateMenuTile(p, "menu-help", UiStrings.T("menu.help_tile"), null, 74, secondaryFont, 30, ShowHelpDialog);
        Grid.SetColumn(btnStats, 0);
        Grid.SetColumn(btnHelp, 2);
        row2.Children.Add(btnStats);
        row2.Children.Add(btnHelp);
        leftCol.Children.Add(row2);

        // Subtle recessed divider line
        var divider = new StackPanel { Margin = new Thickness(0, 0, 0, 24) };
        divider.Children.Add(new Border { Height = 1, Background = AppTheme.IsDark ? Brush("#2D384B") : Brush("#A3ABB6") });
        divider.Children.Add(new Border { Height = 1, Background = AppTheme.IsDark ? Brush("#15FFFFFF") : Brush("#70FFFFFF") });
        leftCol.Children.Add(divider);

        // Row 3: Quick Measurement Tiles (单品测量 | 自动测量)
        var row3 = new Grid();
        row3.ColumnDefinitions.Add(new ColumnDefinition());
        row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row3.ColumnDefinitions.Add(new ColumnDefinition());
        var btnSingle = CreateMenuTile(p, "menu-single", UiStrings.T("menu.single"), null, 76, secondaryFont, 30, (_, _) => OpenWorkspace(false, single: true));
        var btnAuto = CreateMenuTile(p, "menu-auto", UiStrings.T("menu.auto"), UiStrings.T("menu.auto.sub"), 76, secondaryFont, 30,
            (_, _) =>
            {
                var autoWin = new AutomaticMeasurementWindow { Owner = this };
                autoWin.ShowDialog();
                if (!string.IsNullOrWhiteSpace(autoWin.RequestedSwitchProgramPath) && File.Exists(autoWin.RequestedSwitchProgramPath))
                    OpenWorkspace(false, initialProgramPath: autoWin.RequestedSwitchProgramPath, alreadyAuthorized: false);
                else if (autoWin.ConvertedProgram is { } converted)
                    OpenWorkspace(false, initialProgram: converted, alreadyAuthorized: false);
            });
        Grid.SetColumn(btnSingle, 0);
        Grid.SetColumn(btnAuto, 2);
        row3.Children.Add(btnSingle);
        row3.Children.Add(btnAuto);
        leftCol.Children.Add(row3);

        // Right column: Brand Series Wordmark & Sample Loader
        var rightCol = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(34, 24, 16, 0)
        };
        Grid.SetColumn(rightCol, 1);

        var seriesRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        seriesRow.Children.Add(new TextBlock
        {
            Text = AppTheme.BrandSeriesCode,
            FontSize = 36,
            FontWeight = FontWeights.ExtraBold,
            FontStyle = FontStyles.Italic,
            Foreground = Brush(p.HeroTitleColor),
            FontFamily = new FontFamily("Segoe UI")
        });
        seriesRow.Children.Add(new TextBlock
        {
            Text = "series",
            FontSize = 25,
            FontWeight = FontWeights.SemiBold,
            FontStyle = FontStyles.Italic,
            Foreground = Brush(p.HeroSubColor),
            Margin = new Thickness(7, 8, 0, 0),
            FontFamily = new FontFamily("Segoe UI")
        });
        rightCol.Children.Add(seriesRow);
        rightCol.Children.Add(new Border
        {
            Height = 2.5,
            Width = 156,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brush(p.BrandHighlight),
            CornerRadius = new CornerRadius(1),
            Margin = new Thickness(2, 4, 0, 8)
        });
        var subText = UiStrings.CurrentLanguage == "zh-CN" ? AppTheme.BrandSubtitle : UiStrings.T("subtitle.system");
        rightCol.Children.Add(new TextBlock
        {
            Text = subText,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(p.HeroSubColor),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(2, 0, 0, 14)
        });
        var sampleBtn = CreateHeroActionButton(p, "menu-sample", UiStrings.L("载入工件示例…", "Load Sample Workpiece…"), Demo);
        sampleBtn.HorizontalAlignment = HorizontalAlignment.Left;
        rightCol.Children.Add(sampleBtn);
        contentGrid.Children.Add(rightCol);

        // 3. Bottom Utility Bar (1-to-1 instrument layout spec: 整合设定 | 安全性设定 | 选项设定 ...... 关闭退出)
        var bottomBar = new Border
        {
            Background = AppTheme.Grad(p.ChromeTop, p.ChromeBottom),
            BorderBrush = Brush(p.ChromeBorder),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 0, 16, 0)
        };
        Grid.SetRow(bottomBar, 2);
        root.Children.Add(bottomBar);

        var bottomDock = new DockPanel { LastChildFill = false };
        bottomBar.Child = bottomDock;

        var utilLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        utilLeft.Children.Add(CreateFooterButton("menu-integration", UiStrings.T("menu.integration"), (_, _) => ManageIntegration()));
        utilLeft.Children.Add(FooterSep());
        utilLeft.Children.Add(CreateFooterButton("menu-security", UiStrings.T("menu.security"), (_, _) =>
        {
            if (AccessGuard.EnsureAdminAccess(this))
            {
                new AccessProtectionWindow { Owner = this }.ShowDialog();
                RefreshTopMeta();
            }
        }));
        utilLeft.Children.Add(FooterSep());
        utilLeft.Children.Add(CreateFooterButton("menu-options", UiStrings.T("menu.options"), (_, _) =>
        {
            if (AccessGuard.EnsureSettingsAccess(this))
            {
                if (new OptionsWindow { Owner = this }.ShowDialog() == true) BuildLayout();
                else RefreshTopMeta();
            }
        }));
        utilLeft.Children.Add(FooterSep());
        utilLeft.Children.Add(CreateFooterButton("menu-help", UiStrings.L("关于 / 诊断", "About / Logs"), (_, _) => new AboutWindow { Owner = this }.ShowDialog()));
        DockPanel.SetDock(utilLeft, Dock.Left);
        bottomDock.Children.Add(utilLeft);

        var exitBtn = CreateFooterButton("menu-power", UiStrings.T("menu.exit"), (_, _) => Close());
        DockPanel.SetDock(exitBtn, Dock.Right);
        bottomDock.Children.Add(exitBtn);
    }

    private static Border FooterSep() => new()
    {
        Width = 1,
        Height = 20,
        Background = Brush("#454A54"),
        Margin = new Thickness(6, 0, 6, 0)
    };

    private static Button CreateMenuTile(AppTheme.Palette p, string iconName, string title, string? subtitle, double height, double fontSize, double iconSize, RoutedEventHandler onClick)
    {
        var normalBg = AppTheme.Grad(p.TileTop, p.TileBottom);
        var hoverBg = AppTheme.Grad(p.TileHoverTop, p.TileHoverBottom);
        var pressBg = AppTheme.Grad(p.TileBottom, p.TileTop);
        var highlight = Brush(p.BrandHighlight);

        var template = new ControlTemplate(typeof(Button));
        var outer = new FrameworkElementFactory(typeof(Border));
        outer.Name = "Outer";
        outer.SetValue(Border.BackgroundProperty, normalBg);
        outer.SetValue(Border.BorderBrushProperty, Brush(p.TileBorder));
        outer.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(p.TileCornerRadius));

        var inner = new FrameworkElementFactory(typeof(Border));
        inner.Name = "Inner";
        inner.SetValue(Border.BorderBrushProperty, Brush("#28FFFFFF"));
        inner.SetValue(Border.BorderThicknessProperty, new Thickness(1, 1, 1, 0));
        inner.SetValue(Border.CornerRadiusProperty, new CornerRadius(Math.Max(1, p.TileCornerRadius - 1)));
        inner.SetValue(Border.PaddingProperty, UiStrings.IsEnglish ? new Thickness(15, 0, 12, 0) : new Thickness(20, 0, 16, 0));

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        inner.AppendChild(presenter);
        outer.AppendChild(inner);
        template.VisualTree = outer;

        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Outer"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, highlight, "Outer"));
        template.Triggers.Add(hover);

        var press = new Trigger { Property = Button.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(Border.BackgroundProperty, pressBg, "Outer"));
        press.Setters.Add(new Setter(Border.BorderBrushProperty, highlight, "Outer"));
        template.Triggers.Add(press);

        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = InstrumentIcons.Create(iconName, iconSize, highlight, Brushes.White);
        icon.Margin = new Thickness(0, 0, UiStrings.IsEnglish ? 13 : 18, 0);
        content.Children.Add(icon);

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(p.TileText)
        });
        if (!string.IsNullOrEmpty(subtitle))
        {
            labels.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = Brush(p.TileSubText),
                Margin = new Thickness(0, 3, 0, 0)
            });
        }
        content.Children.Add(labels);

        var btn = new Button
        {
            Height = height,
            Cursor = System.Windows.Input.Cursors.Hand,
            Template = template,
            Content = content
        };
        btn.Click += onClick;
        return btn;
    }

    private static Button CreateFooterButton(string iconName, string label, RoutedEventHandler onClick)
    {
        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "Bd";
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        bd.SetValue(Border.PaddingProperty, new Thickness(12, 6, 12, 6));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        template.VisualTree = bd;

        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Brush("#3E4654"), "Bd"));
        template.Triggers.Add(hover);

        var press = new Trigger { Property = Button.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(Border.BackgroundProperty, Brush("#2A2F38"), "Bd"));
        template.Triggers.Add(press);

        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = InstrumentIcons.Create(iconName, 17, Brush("#D8DDE4"), Brush("#D8DDE4"));
        icon.Margin = new Thickness(0, 0, 8, 0);
        stack.Children.Add(icon);
        stack.Children.Add(new TextBlock { Text = label, Foreground = Brush("#E3E7ED"), FontSize = 12 });

        var btn = new Button
        {
            Template = template,
            Cursor = System.Windows.Input.Cursors.Hand,
            Content = stack
        };
        btn.Click += onClick;
        return btn;
    }

    private static Button CreateHeroActionButton(AppTheme.Palette p, string iconName, string label, RoutedEventHandler onClick)
    {
        var stroke = AppTheme.IsDark ? Brush("#DCE6F5") : InstrumentIcons.DarkStroke;
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = InstrumentIcons.Create(iconName, 16, stroke, stroke);
        icon.Margin = new Thickness(0, 0, 7, 0);
        stack.Children.Add(icon);
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brush(p.TextPrimary) });

        var btn = new Button
        {
            Padding = new Thickness(14, 7, 16, 7),
            Content = stack
        };
        btn.Click += onClick;
        return btn;
    }

    private static Viewbox BuildInstrumentSilhouette(AppTheme.Palette p)
    {
        var dark = AppTheme.IsDark;
        var c = new Canvas { Width = 280, Height = 500, Opacity = dark ? 0.42 : 0.72 };

        var darkBody = new LinearGradientBrush(Color.FromRgb(92, 99, 109), Color.FromRgb(56, 61, 68), 0);
        var midMetal = new LinearGradientBrush(Color.FromRgb(158, 165, 175), Color.FromRgb(110, 117, 128), 0);
        var lightMetal = new LinearGradientBrush(Color.FromRgb(206, 211, 218), Color.FromRgb(166, 173, 183), 0);

        var head = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M112,24 L280,24 L280,190 L132,190 L112,158 Z"),
            Fill = darkBody,
            Stroke = Brush("#484E57"),
            StrokeThickness = 1.2
        };
        c.Children.Add(head);

        var bezel = new Rectangle { Width = 140, Height = 82, Fill = midMetal, Stroke = Brush("#636B77"), StrokeThickness = 1, RadiusX = 2, RadiusY = 2 };
        Canvas.SetLeft(bezel, 140); Canvas.SetTop(bezel, 46);
        c.Children.Add(bezel);

        var trim = new Rectangle { Width = 140, Height = 3, Fill = Brush(p.BrandHighlight) };
        Canvas.SetLeft(trim, 140); Canvas.SetTop(trim, 128);
        c.Children.Add(trim);

        var barrel = new Rectangle { Width = 86, Height = 44, Fill = Brush("#363B43"), Stroke = Brush("#262A30"), StrokeThickness = 1 };
        Canvas.SetLeft(barrel, 158); Canvas.SetTop(barrel, 190);
        c.Children.Add(barrel);

        var ring = new Rectangle { Width = 78, Height = 3, Fill = Brush("#5500E65B") };
        Canvas.SetLeft(ring, 162); Canvas.SetTop(ring, 234);
        c.Children.Add(ring);

        var col = new Rectangle { Width = 52, Height = 310, Fill = lightMetal, Stroke = Brush("#929BA7"), StrokeThickness = 1 };
        Canvas.SetLeft(col, 228); Canvas.SetTop(col, 190);
        c.Children.Add(col);

        var stageGlass = new Rectangle { Width = 114, Height = 8, Fill = Brush("#88B8D8C8"), Stroke = Brush("#6C8279"), StrokeThickness = 1 };
        Canvas.SetLeft(stageGlass, 134); Canvas.SetTop(stageGlass, 376);
        c.Children.Add(stageGlass);

        var stageTop = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M96,384 L280,384 L280,410 L82,410 Z"),
            Fill = midMetal,
            Stroke = Brush("#747D8A"),
            StrokeThickness = 1
        };
        c.Children.Add(stageTop);

        var baseBody = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M72,410 L280,410 L280,500 L56,500 Z"),
            Fill = darkBody,
            Stroke = Brush("#444A53"),
            StrokeThickness = 1.2
        };
        c.Children.Add(baseBody);

        return new Viewbox { Child = c, Stretch = Stretch.Uniform };
    }

    private void RefreshTopMeta()
    {
        if (_topUserMeta is null) return;
        _topUserMeta.Text = AccessGuard.ActiveUser is not null ? AccessGuard.ActiveUserLabel : "";
    }

    private void ShowHelpDialog(object sender, RoutedEventArgs e)
    {
        new WorkflowHelpWindow { Owner = this }.ShowDialog();
    }

    private void OpenSetupInteractive()
    {
        if (!AccessGuard.EnsureSettingsAccess(this)) return;
        LocalSettings settings;
        try { settings = LocalSettingsStore.Load(); } catch { settings = new LocalSettings(); }
        var entry = new SetupEntryWindow(settings.RecentPrograms) { Owner = this };
        if (entry.ShowDialog() != true) return;
        switch (entry.Action)
        {
            case SetupEntryAction.New:
                OpenWorkspace(false, startNewSetup: true, alreadyAuthorized: true);
                break;
            case SetupEntryAction.Browse:
            {
                var browser = new ProgramBrowserWindow(settings.DataDirectory, false) { Owner = this };
                if (browser.ShowDialog() == true && !string.IsNullOrWhiteSpace(browser.SelectedPath))
                    OpenWorkspace(false, initialProgramPath: browser.SelectedPath, alreadyAuthorized: true);
                break;
            }
            case SetupEntryAction.OpenRecent:
                if (!string.IsNullOrWhiteSpace(entry.SelectedFilePath))
                    OpenWorkspace(false, initialProgramPath: entry.SelectedFilePath, alreadyAuthorized: true);
                break;
        }
    }

    private void ManageRecognition()
    {
        if (!AccessGuard.EnsureSettingsAccess(this)) return;
        var editor = new ModelRecognitionWindow { Owner = this };
        if (editor.ShowDialog() == true && File.Exists(editor.SelectedPlanPath))
            OpenWorkspace(true, initialProgramPath: editor.SelectedPlanPath, alreadyAuthorized: true);
    }

    private void ManageIntegration()
    {
        if (!AccessGuard.EnsureSettingsAccess(this)) return;
        var editor = new IntegrationWindow { Owner = this };
        if (editor.ShowDialog() == true && File.Exists(editor.SelectedPlanPath))
            OpenWorkspace(true, initialProgramPath: editor.SelectedPlanPath, alreadyAuthorized: true);
    }

    internal MainWindow OpenWorkspace(bool production, bool diagnostic = false, string? dataDir = null, string? initialProgramPath = null, bool single = false, bool startNewSetup = false, MeasurementProgram? initialProgram = null, bool alreadyAuthorized = false)
    {
        if (!production && !single && !diagnostic && !alreadyAuthorized && !AccessGuard.EnsureSettingsAccess(this)) return null!;
        var workspace = new MainWindow(production, diagnostic, dataDir, initialProgramPath, single, startNewSetup, initialProgram);
        workspace.Closed += (_, _) =>
        {
            if (!diagnostic && IsLoaded) { Show(); Activate(); }
        };
        workspace.Show();
        if (!diagnostic) workspace.Activate();
        Hide();
        return workspace;
    }

    private async void Demo(object sender, RoutedEventArgs e)
    {
        var picker = new SampleWindow { Owner = this };
        if (picker.ShowDialog() != true) return;
        var workspace = OpenWorkspace(false);
        if (workspace == null) return;
        await workspace.LoadExampleAsync(picker.SelectedSample);
    }
}
