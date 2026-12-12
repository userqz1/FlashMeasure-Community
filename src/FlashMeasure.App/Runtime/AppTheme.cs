using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;

namespace FlashMeasure.App;

/// <summary>
/// Centralized color and brand token registry (single unified classic instrument theme + configurable brand titles).
/// </summary>
public static class AppTheme
{
    public static string ProductVersion => CommercialRuntime.ProductVersion;

    /// <summary>Clamps a dialog's initial and minimum dimensions to the active monitor work area so footers never fall off-screen on 1080p @ 125–150% DPI.</summary>
    public static void ApplyWorkAreaBounds(Window window, double preferredWidth, double preferredHeight, double minWidth, double minHeight, double margin = 24)
    {
        var wa = SystemParameters.WorkArea;
        var maxW = Math.Max(420, wa.Width - margin);
        var maxH = Math.Max(340, wa.Height - margin);
        window.Width = Math.Min(preferredWidth, maxW);
        window.Height = Math.Min(preferredHeight, maxH);
        window.MinWidth = Math.Min(minWidth, maxW);
        window.MinHeight = Math.Min(minHeight, maxH);
    }
    public sealed record Palette(
        string Key,
        string DisplayName,
        string Description,
        // Surface hierarchy
        string WindowBg,
        string PanelBg,
        string SurfaceBg,
        string ToolbarBgTop,
        string ToolbarBgBottom,
        string CardBg,
        string InputBg,
        string DataGridBg,
        string DataGridAltBg,
        string DataGridHeaderTop,
        string DataGridHeaderBottom,
        string DataGridGridLine,
        string BorderStd,
        string BorderLight,
        // Typography
        string TextPrimary,
        string TextSecondary,
        // Primary & mode accents
        string Accent,
        string AccentDark,
        string BrandHighlight,
        string SetupTop,
        string SetupBottom,
        string SetupBorder,
        string RunTop,
        string RunBottom,
        string RunBorder,
        string SingleTop,
        string SingleBottom,
        string SingleBorder,
        // Buttons
        string BtnNormalTop,
        string BtnNormalBottom,
        string BtnHoverTop,
        string BtnHoverBottom,
        string BtnPressedBg,
        string BtnBorder,
        // Chrome / Hero / Console
        string ChromeTop,
        string ChromeBottom,
        string ChromeBorder,
        string HeroTop,
        string HeroMid,
        string HeroBottom,
        string HeroTitleColor,
        string HeroSubColor,
        string TileTop,
        string TileBottom,
        string TileHoverTop,
        string TileHoverBottom,
        string TileBorder,
        string TileText,
        string TileSubText,
        string ConsoleBg,
        string ConsoleBorder,
        string DarkPanel,
        double ControlCornerRadius,
        double TileCornerRadius
    );

    public static readonly Palette IndustrialClassic = new(
        Key: "industrial-classic",
        DisplayName: "经典仪器灰（标准配色）",
        Description: "银灰拉丝面板、炭黑操作磁贴、高对比 OLED 结果栏与绿/蓝/橙功能色带。",
        WindowBg: "#D5DAE1",
        PanelBg: "#E6E9EE",
        SurfaceBg: "#F5F6F8",
        ToolbarBgTop: "#F4F5F7",
        ToolbarBgBottom: "#E1E5EB",
        CardBg: "#EDF0F4",
        InputBg: "#FFFFFF",
        DataGridBg: "#FFFFFF",
        DataGridAltBg: "#F7F9FB",
        DataGridHeaderTop: "#F5F6F8",
        DataGridHeaderBottom: "#E0E4EA",
        DataGridGridLine: "#E2E6EB",
        BorderStd: "#9FA7B2",
        BorderLight: "#CBD1D9",
        TextPrimary: "#1F242B",
        TextSecondary: "#56606D",
        Accent: "#2C7FD0",
        AccentDark: "#1E5EA6",
        BrandHighlight: "#EA8322",
        SetupTop: "#34A853",
        SetupBottom: "#278841",
        SetupBorder: "#1F6F34",
        RunTop: "#3388DC",
        RunBottom: "#226BB8",
        RunBorder: "#1A5594",
        SingleTop: "#A258CC",
        SingleBottom: "#843EB0",
        SingleBorder: "#682C8E",
        BtnNormalTop: "#FCFDFF",
        BtnNormalBottom: "#E2E6EC",
        BtnHoverTop: "#F2F8FE",
        BtnHoverBottom: "#DDECFD",
        BtnPressedBg: "#CED8E4",
        BtnBorder: "#9CA5B0",
        ChromeTop: "#2A2D32",
        ChromeBottom: "#1A1C20",
        ChromeBorder: "#121417",
        HeroTop: "#EFF1F4",
        HeroMid: "#DCE0E6",
        HeroBottom: "#C0C6CF",
        HeroTitleColor: "#1E232A",
        HeroSubColor: "#363E4A",
        TileTop: "#3B3F46",
        TileBottom: "#25282D",
        TileHoverTop: "#4A4F58",
        TileHoverBottom: "#2F333A",
        TileBorder: "#1B1D21",
        TileText: "#FFFFFF",
        TileSubText: "#A7B0BC",
        ConsoleBg: "#464B53",
        ConsoleBorder: "#2A2D33",
        DarkPanel: "#101317",
        ControlCornerRadius: 2,
        TileCornerRadius: 3
    );

    public static IReadOnlyList<Palette> Presets { get; } = [IndustrialClassic];

    public static Palette Current { get; private set; } = IndustrialClassic;
    public static string BrandName { get; private set; } = "FLASH MEASURE";
    public static string BrandChineseTitle { get; private set; } = "闪测工作台";
    public static string BrandSeriesCode { get; private set; } = "FM";
    public static string BrandSubtitle { get; private set; } = "二维图像尺寸测量系统";

    public static event Action? ThemeChanged;

    private static ImageSource? _cachedLogo;
    private static ImageSource? _cachedWindowIcon;

    public static ImageSource? LogoImage
    {
        get
        {
            if (_cachedLogo is not null) return _cachedLogo;
            try
            {
                var bmp = new BitmapImage(new Uri("pack://application:,,,/Assets/logo_256.png", UriKind.Absolute));
                bmp.Freeze();
                _cachedLogo = bmp;
            }
            catch { }
            return _cachedLogo;
        }
    }

    public static ImageSource? WindowIconImage
    {
        get
        {
            if (_cachedWindowIcon is not null) return _cachedWindowIcon;
            try
            {
                var bmp = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
                bmp.Freeze();
                _cachedWindowIcon = bmp;
            }
            catch { _cachedWindowIcon = LogoImage; }
            return _cachedWindowIcon;
        }
    }

    public static Palette Resolve(string? key) => IndustrialClassic;

    public static SolidColorBrush Solid(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public static LinearGradientBrush Grad(string topHex, string bottomHex, double angle = 90)
    {
        var g = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(topHex)!, (Color)ColorConverter.ConvertFromString(bottomHex)!, angle);
        g.Freeze();
        return g;
    }

    public static void ApplyFromSettings(LocalSettings settings)
    {
        BrandName = string.IsNullOrWhiteSpace(settings.BrandName) ? "FLASH MEASURE" : settings.BrandName.Trim();
        BrandChineseTitle = string.IsNullOrWhiteSpace(settings.BrandChineseTitle) ? "闪测工作台" : settings.BrandChineseTitle.Trim();
        BrandSeriesCode = string.IsNullOrWhiteSpace(settings.BrandSeriesCode) ? "FM" : settings.BrandSeriesCode.Trim();
        BrandSubtitle = string.IsNullOrWhiteSpace(settings.BrandSubtitle) ? "二维图像尺寸测量系统" : settings.BrandSubtitle.Trim();
        Apply("industrial-classic");
    }

    public static void Apply(string? themeKey)
    {
        var p = IndustrialClassic;
        Current = p;

        if (Application.Current is not null)
        {
            var r = Application.Current.Resources;
            r["WindowBg"] = Solid(p.WindowBg);
            r["PanelBg"] = Solid(p.PanelBg);
            r["SurfaceBg"] = Solid(p.SurfaceBg);
            r["ToolbarBg"] = Grad(p.ToolbarBgTop, p.ToolbarBgBottom);
            r["CardBg"] = Solid(p.CardBg);
            r["InputBg"] = Solid(p.InputBg);
            r["DataGridBg"] = Solid(p.DataGridBg);
            r["DataGridAltBg"] = Solid(p.DataGridAltBg);
            r["DataGridHeaderBg"] = Grad(p.DataGridHeaderTop, p.DataGridHeaderBottom);
            r["DataGridGridLine"] = Solid(p.DataGridGridLine);
            r["BorderBrushStd"] = Solid(p.BorderStd);
            r["BorderBrushLight"] = Solid(p.BorderLight);
            r["TextPrimary"] = Solid(p.TextPrimary);
            r["TextSecondary"] = Solid(p.TextSecondary);
            r["Accent"] = Solid(p.Accent);
            r["AccentDark"] = Solid(p.AccentDark);
            r["OrangeIcon"] = Solid(p.BrandHighlight);
            r["SetupGreen"] = Solid(p.SetupTop);
            r["RunBlue"] = Solid(p.RunTop);
            r["SingleAmber"] = Solid(p.SingleTop);
            r["DarkChrome"] = Solid(p.ChromeTop);
            r["DarkPanel"] = Solid(p.DarkPanel);
            r["ConsoleBg"] = Solid(p.ConsoleBg);
            r["ConsoleBorder"] = Solid(p.ConsoleBorder);
            r["ButtonBgNormal"] = Grad(p.BtnNormalTop, p.BtnNormalBottom);
            r["ButtonBgHover"] = Grad(p.BtnHoverTop, p.BtnHoverBottom);
            r["ButtonBgPressed"] = Solid(p.BtnPressedBg);
            r["ButtonBorderBrush"] = Solid(p.BtnBorder);
            r["BlueActionBg"] = Grad(p.RunTop, p.RunBottom);
            r["BlueActionHover"] = Grad(p.Accent, p.AccentDark);
            r["TileNormalBg"] = Grad(p.TileTop, p.TileBottom);
            r["TileHoverBg"] = Grad(p.TileHoverTop, p.TileHoverBottom);
            r["ControlRadius"] = new CornerRadius(p.ControlCornerRadius);
            r["TileRadius"] = new CornerRadius(p.TileCornerRadius);
        }

        ThemeChanged?.Invoke();
    }

    public static (Brush Bg, Brush Border) ModeBannerBrushes(bool production, bool single)
    {
        var p = Current;
        if (single) return (Grad(p.SingleTop, p.SingleBottom), Solid(p.SingleBorder));
        if (production) return (Grad(p.RunTop, p.RunBottom), Solid(p.RunBorder));
        return (Grad(p.SetupTop, p.SetupBottom), Solid(p.SetupBorder));
    }

    public static bool IsDark => false;
}
