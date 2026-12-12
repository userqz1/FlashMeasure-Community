using System.Globalization;

namespace FlashMeasure.Core;

/// <summary>Result of an ISO 286-1:2010 / ISO 286-2:2010 (GB/T 1800.1 / 1800.2) hole or shaft limit-deviation lookup.</summary>
public sealed record Iso286FitResult(
    string Code,
    bool IsHole,
    string Letter,
    int Grade,
    double NominalMm,
    double UpperDeviationMm,
    double LowerDeviationMm,
    double UpperLimitMm,
    double LowerLimitMm,
    double ToleranceWidthMm,
    string SizeBandLabel,
    string FitCategory);

/// <summary>Curated industrial ISO 286 tolerance code entry for quick selection UIs.</summary>
public sealed record Iso286CodeSpec(
    string Code,
    bool IsHole,
    string FitCategory,
    string Description);

/// <summary>
/// ISO 286-1:2010 / ISO 286-2:2010 (equivalent to GB/T 1800.1 / GB/T 1800.2) limits and fits calculator
/// for standard nominal sizes up to 500 mm (covering IT4–IT13 and common industrial hole/shaft classes).
/// All table values are stored directly in official integer micrometres (µm) to eliminate formula rounding drift.
/// </summary>
public static class Iso286Fits
{
    /// <summary>Upper bounds (mm) of the 13 ISO 286-1 standard nominal size steps up to 500 mm.</summary>
    public static readonly double[] StepUpperBoundsMm =
        [3, 6, 10, 18, 30, 50, 80, 120, 180, 250, 315, 400, 500];

    public static readonly string[] StepLabels =
    [
        "≤ 3", "> 3 ~ 6", "> 6 ~ 10", "> 10 ~ 18", "> 18 ~ 30", "> 30 ~ 50",
        "> 50 ~ 80", "> 80 ~ 120", "> 120 ~ 180", "> 180 ~ 250", "> 250 ~ 315",
        "> 315 ~ 400", "> 400 ~ 500"
    ];

    // Official ISO 286-1:2010 Table 1 standard tolerance widths IT4..IT13 in µm (index = grade - 4).
    private static readonly int[][] ItGradesUm =
    [
        // IT4 (needed for Delta = IT5 - IT4)
        [3, 4, 4, 5, 6, 7, 8, 10, 12, 14, 16, 18, 20],
        // IT5
        [4, 5, 6, 8, 9, 11, 13, 15, 18, 20, 23, 25, 27],
        // IT6
        [6, 8, 9, 11, 13, 16, 19, 22, 25, 29, 32, 36, 40],
        // IT7
        [10, 12, 15, 18, 21, 25, 30, 35, 40, 46, 52, 57, 63],
        // IT8
        [14, 18, 22, 27, 33, 39, 46, 54, 63, 72, 81, 89, 97],
        // IT9
        [25, 30, 36, 43, 52, 62, 74, 87, 100, 115, 130, 140, 155],
        // IT10
        [40, 48, 58, 70, 84, 100, 120, 140, 160, 185, 210, 230, 250],
        // IT11
        [60, 75, 90, 110, 130, 160, 190, 220, 250, 290, 320, 360, 400],
        // IT12
        [100, 120, 150, 180, 210, 250, 300, 350, 400, 460, 520, 570, 630],
        // IT13
        [140, 180, 220, 270, 330, 390, 460, 540, 630, 720, 810, 890, 970]
    ];

    // Official ISO 286-1:2010 Table 2 shaft upper deviations es (µm, negative) for clearance letters d, e, f, g.
    private static readonly int[] ShaftD_es = [-20, -30, -40, -50, -65, -80, -100, -120, -145, -170, -190, -210, -230];
    private static readonly int[] ShaftE_es = [-14, -20, -25, -32, -40, -50, -60, -72, -85, -100, -110, -125, -135];
    private static readonly int[] ShaftF_es = [-6, -10, -13, -16, -20, -25, -30, -36, -43, -50, -56, -62, -68];
    private static readonly int[] ShaftG_es = [-2, -4, -5, -6, -7, -9, -10, -12, -14, -15, -17, -18, -20];

    // Official ISO 286-1:2010 Table 2 shaft lower deviations ei (µm, positive) for transition/interference letters k(IT4..7), m, n, p.
    private static readonly int[] ShaftK_ei = [0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 4, 4, 5];
    private static readonly int[] ShaftM_ei = [2, 4, 6, 7, 8, 9, 11, 13, 15, 17, 20, 21, 23];
    private static readonly int[] ShaftN_ei = [4, 8, 10, 12, 15, 17, 20, 23, 27, 31, 34, 37, 40];
    private static readonly int[] ShaftP_ei = [6, 12, 15, 18, 22, 26, 32, 37, 43, 50, 56, 62, 68];

    public static IReadOnlyList<Iso286CodeSpec> CommonHoleCodes { get; } =
    [
        new("H6", true, "基准孔（精密）", "基孔制高精密配合基准孔（精密轴承座/导套）"),
        new("H7", true, "基准孔（最常用）", "基孔制首选基准孔，配 g6/h6/js6/k6/m6/p6"),
        new("H8", true, "基准孔（一般）", "基孔制一般机加工孔，配 f7/e8/h8"),
        new("H9", true, "基准孔（较松）", "基孔制较松动配合或大间隙导向孔，配 d9/e9"),
        new("H10", true, "基准孔（一般粗）", "一般非精密定位孔或冲压孔"),
        new("H11", true, "基准孔（自由）", "自由间隙孔、销孔或冲裁通孔"),
        new("G6", true, "间隙配合（精密滑动）", "精密滑动配合孔，极小稳定间隙"),
        new("G7", true, "间隙配合（滑动）", "精密导向/滑动配合孔（配 h6）"),
        new("F7", true, "间隙配合（转动）", "一般转动/滑动配合孔（配 h6）"),
        new("F8", true, "间隙配合（中等转动）", "中等转速轴承衬套或滑动孔"),
        new("E8", true, "间隙配合（大间隙）", "较大间隙转动配合孔（温差/长轴）"),
        new("E9", true, "间隙配合（宽松）", "宽松转动配合孔"),
        new("D9", true, "间隙配合（自由）", "大间隙自由转动或热膨胀补偿孔"),
        new("JS6", true, "对称过渡（精密）", "以零线对称分布（±IT6/2），精密定位孔"),
        new("JS7", true, "对称过渡（常用）", "以零线对称分布（±IT7/2），易拆装定位孔"),
        new("JS8", true, "对称过渡（一般）", "以零线对称分布（±IT8/2）"),
        new("K6", true, "过渡配合（紧定位）", "精密定位过渡孔（轻微过盈或极小间隙）"),
        new("K7", true, "过渡配合（常用）", "常规过渡定位孔（齿轮/联轴器内孔）"),
        new("M6", true, "过渡配合（偏紧）", "较紧过渡配合孔（需轻击装配）"),
        new("M7", true, "过渡配合（偏紧常用）", "较紧过渡配合孔（ES = 0，常配 h6）"),
        new("N6", true, "过渡/微过盈", "紧密定位孔，多呈微小过盈"),
        new("N7", true, "过渡/微过盈", "紧密定位孔，适合静止联接"),
        new("P6", true, "过盈配合（轻压）", "轻压入过盈配合孔"),
        new("P7", true, "过盈配合（压配）", "标准压配孔（配 h6 构成基轴制过盈配合）")
    ];

    public static IReadOnlyList<Iso286CodeSpec> CommonShaftCodes { get; } =
    [
        new("h5", false, "基准轴（高精密）", "基轴制高精密基准轴（精密主轴/量规）"),
        new("h6", false, "基准轴（最常用）", "基轴制首选基准轴，与 H7 组成常规滑动/定位配合"),
        new("h7", false, "基准轴（一般）", "一般定位轴或光轴（es = 0）"),
        new("h8", false, "基准轴（一般）", "一般传动轴与冷拔光圆"),
        new("h9", false, "基准轴（宽松）", "一般定位销/低精度轴"),
        new("h11", false, "基准轴（自由）", "自由配合轴、铆钉/拉杆"),
        new("g5", false, "间隙配合（精密滑动）", "高精密滑动轴，极小稳定间隙（配 H6）"),
        new("g6", false, "间隙配合（最常用滑动）", "精密滑动/导柱轴（经典 H7/g6 配合）"),
        new("f6", false, "间隙配合（精密转动）", "精密转动轴（配 H7 齿轮/轴套）"),
        new("f7", false, "间隙配合（最常用转动）", "常规转动配合轴（经典 H7/f7、H8/f7）"),
        new("f8", false, "间隙配合（一般转动）", "一般机械滑动/转动轴"),
        new("e7", false, "间隙配合（大间隙转动）", "较高转速/大跨距轴承轴（配 H8）"),
        new("e8", false, "间隙配合（大间隙）", "大间隙易装配转动轴（经典 H8/e8）"),
        new("e9", false, "间隙配合（宽松）", "宽松转动配合轴"),
        new("d8", false, "间隙配合（自由转动）", "自由转动或补偿较大热变形轴"),
        new("d9", false, "间隙配合（大间隙）", "自由间隙轴（经典 H9/d9）"),
        new("js5", false, "对称过渡（高精密）", "零线对称分布（±IT5/2），精密定位轴"),
        new("js6", false, "对称过渡（最常用）", "零线对称分布（±IT6/2），经典 H7/js6 定位配合"),
        new("js7", false, "对称过渡（一般）", "零线对称分布（±IT7/2），可手动拆装"),
        new("k5", false, "过渡配合（精密紧）", "轴承内圈常用精密定位轴"),
        new("k6", false, "过渡配合（最常用）", "经典 H7/k6 紧密定位配合（齿轮/皮带轮）"),
        new("m5", false, "过渡配合（偏紧）", "精密较紧过渡定位轴"),
        new("m6", false, "过渡配合（偏紧常用）", "经典 H7/m6 较紧过渡配合（联轴器/蜗轮）"),
        new("n5", false, "过盈/紧密定位", "紧密过盈定位轴"),
        new("n6", false, "过盈/紧密定位", "经典 H7/n6 紧密定位/轻过盈配合"),
        new("p6", false, "过盈配合（压配）", "经典 H7/p6 压入过盈配合（衬套/定位销）")
    ];

    public static IReadOnlyList<Iso286CodeSpec> AllCommonCodes { get; } =
        [.. CommonHoleCodes, .. CommonShaftCodes];

    /// <summary>Finds the 0-based ISO 286 diameter step index for 0 &lt; nominalMm &lt;= 500 mm, or -1 if out of range.</summary>
    public static int FindStepIndex(double nominalMm)
    {
        if (!double.IsFinite(nominalMm) || nominalMm <= 0 || nominalMm > 500.0) return -1;
        for (var i = 0; i < StepUpperBoundsMm.Length; i++)
            if (nominalMm <= StepUpperBoundsMm[i]) return i;
        return -1;
    }

    /// <summary>Returns the official ISO 286-1 Table 1 IT grade width in µm for grade 4..13.</summary>
    public static int GetItWidthUm(int stepIndex, int grade)
    {
        if (stepIndex < 0 || stepIndex >= StepUpperBoundsMm.Length || grade < 4 || grade > 13)
            throw new ArgumentOutOfRangeException(nameof(grade), "仅支持 ISO 286 公差等级 IT4～IT13（0 < D ≤ 500 mm）。");
        return ItGradesUm[grade - 4][stepIndex];
    }

    /// <summary>Parses a standard ISO 286 code such as "H7", "g6", "JS7", "js6", "M7", "p6".</summary>
    public static bool TryParseCode(string? rawCode, out bool isHole, out string letter, out int grade, out string error)
    {
        isHole = false;
        letter = "";
        grade = 0;
        error = "";
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            error = "请输入 ISO 286 公差带代号（例如 H7、g6、JS7、k6）。";
            return false;
        }
        var s = rawCode.Trim();
        var split = 0;
        while (split < s.Length && char.IsLetter(s[split])) split++;
        if (split == 0 || split == s.Length)
        {
            error = $"公差带代号「{s}」格式无效，请按「字母+等级」输入（如 H7、h6、g6、JS7）。";
            return false;
        }

        var let = s[..split];
        var numPart = s[split..];
        if (!int.TryParse(numPart, NumberStyles.None, CultureInfo.InvariantCulture, out var g) || g < 5 || g > 13)
        {
            error = $"公差等级「{numPart}」超出内置范围（支持 IT5～IT13）。";
            return false;
        }

        var allUpper = let.All(char.IsUpper);
        var allLower = let.All(char.IsLower);
        if (!allUpper && !allLower)
        {
            // Accept common technician shorthand "Js7" -> treat by first letter case (J=Hole, j=Shaft)
            if (let.Equals("Js", StringComparison.Ordinal)) { allUpper = true; let = "JS"; }
            else
            {
                error = $"公差带代号「{s}」大小写混用：孔请用大写（如 H7、JS7），轴请用小写（如 h6、js6）。";
                return false;
            }
        }

        var upperLet = let.ToUpperInvariant();
        if (upperLet is not ("D" or "E" or "F" or "G" or "H" or "JS" or "K" or "M" or "N" or "P"))
        {
            error = $"暂未内置公差带字母「{let}」（已支持孔 D/E/F/G/H/JS/K/M/N/P 与轴 d/e/f/g/h/js/k/m/n/p）。";
            return false;
        }

        isHole = allUpper;
        letter = allUpper ? upperLet : upperLet.ToLowerInvariant();
        grade = g;
        return true;
    }

    /// <summary>Looks up exact ISO 286-1/2:2010 upper and lower limit deviations in mm for nominal size (0 &lt; D &lt;= 500 mm).</summary>
    public static bool TryLookup(double nominalMm, string? code, out Iso286FitResult? result, out string error)
    {
        result = null;
        if (!TryParseCode(code, out var isHole, out var letter, out var grade, out error))
            return false;

        var step = FindStepIndex(nominalMm);
        if (step < 0)
        {
            error = $"公称尺寸 {nominalMm:0.###} mm 超出 ISO 286 内置查表范围（0 < D ≤ 500 mm）。";
            return false;
        }

        double itUm = GetItWidthUm(step, grade);
        double upperUm;
        double lowerUm;

        var upperLet = letter.ToUpperInvariant();
        if (upperLet == "JS")
        {
            // ISO 286-1:2010: JS/js is symmetrically split ±IT/2 (preserving .5 µm for odd IT7..IT11)
            upperUm = itUm * 0.5;
            lowerUm = -upperUm;
        }
        else if (!isHole)
        {
            // SHAFTS (lowercase)
            switch (letter)
            {
                case "d": upperUm = ShaftD_es[step]; lowerUm = upperUm - itUm; break;
                case "e": upperUm = ShaftE_es[step]; lowerUm = upperUm - itUm; break;
                case "f": upperUm = ShaftF_es[step]; lowerUm = upperUm - itUm; break;
                case "g": upperUm = ShaftG_es[step]; lowerUm = upperUm - itUm; break;
                case "h": upperUm = 0; lowerUm = -itUm; break;
                case "k":
                    // ISO 286-1 Table 2: k has ei > 0 for IT4..IT7; for IT >= 8, ei = 0
                    lowerUm = grade <= 7 ? ShaftK_ei[step] : 0;
                    upperUm = lowerUm + itUm;
                    break;
                case "m": lowerUm = ShaftM_ei[step]; upperUm = lowerUm + itUm; break;
                case "n": lowerUm = ShaftN_ei[step]; upperUm = lowerUm + itUm; break;
                case "p": lowerUm = ShaftP_ei[step]; upperUm = lowerUm + itUm; break;
                default:
                    error = $"不支持的轴公差带：{letter}{grade}";
                    return false;
            }
        }
        else
        {
            // HOLES (uppercase) — exact ISO 286-1:2010 Table 3 rules including Delta = IT_n - IT_{n-1}
            double deltaUm = (step > 0 && grade <= 8) ? (GetItWidthUm(step, grade) - GetItWidthUm(step, grade - 1)) : 0;
            switch (letter)
            {
                case "D": lowerUm = -ShaftD_es[step]; upperUm = lowerUm + itUm; break;
                case "E": lowerUm = -ShaftE_es[step]; upperUm = lowerUm + itUm; break;
                case "F": lowerUm = -ShaftF_es[step]; upperUm = lowerUm + itUm; break;
                case "G": lowerUm = -ShaftG_es[step]; upperUm = lowerUm + itUm; break;
                case "H": lowerUm = 0; upperUm = itUm; break;
                case "K":
                    // ISO 286-1 Table 3: for <= 3 mm, ES = 0; for > 3 mm & IT <= 8, ES = -ei(k) + Delta; for IT >= 9, ES = 0
                    upperUm = (step == 0 || grade >= 9) ? 0 : (-ShaftK_ei[step] + deltaUm);
                    lowerUm = upperUm - itUm;
                    break;
                case "M":
                    // ISO 286-1 Table 3: for <= 3 mm, ES = -2; for > 3 mm & IT <= 8, ES = -ei(m) + Delta (special ISO 286 M6 250..315 = -9); for IT >= 9, ES = -ei(m)
                    if (step == 0) upperUm = -ShaftM_ei[0];
                    else if (grade <= 8) upperUm = (step == 10 && grade == 6) ? -9 : (-ShaftM_ei[step] + deltaUm);
                    else upperUm = -ShaftM_ei[step];
                    lowerUm = upperUm - itUm;
                    break;
                case "N":
                    // ISO 286-1 Table 3: for <= 3 mm, ES = -4; for > 3 mm & IT <= 8, ES = -ei(n) + Delta; for IT >= 9 (>3mm), ES = 0
                    if (step == 0) upperUm = -ShaftN_ei[0];
                    else if (grade <= 8) upperUm = -ShaftN_ei[step] + deltaUm;
                    else upperUm = 0;
                    lowerUm = upperUm - itUm;
                    break;
                case "P":
                    // ISO 286-1 Table 3: for <= 3 mm, ES = -6; for > 3 mm & IT <= 7, ES = -ei(p) + Delta; for IT >= 8, ES = -ei(p)
                    if (step == 0) upperUm = -ShaftP_ei[0];
                    else if (grade <= 7) upperUm = -ShaftP_ei[step] + deltaUm;
                    else upperUm = -ShaftP_ei[step];
                    lowerUm = upperUm - itUm;
                    break;
                default:
                    error = $"不支持的孔公差带：{letter}{grade}";
                    return false;
            }
        }

        var upperMm = Math.Round(upperUm / 1000.0, 6);
        var lowerMm = Math.Round(lowerUm / 1000.0, 6);
        var widthMm = Math.Round(itUm / 1000.0, 6);
        var canonical = $"{letter}{grade}";
        var category = upperLet switch
        {
            "H" => isHole ? "基孔制基准孔" : "基轴制基准轴",
            "D" or "E" or "F" or "G" => "间隙配合",
            "JS" or "K" or "M" => "过渡配合",
            "N" => "过渡/紧密配合",
            "P" => "过盈配合",
            _ => "标准配合"
        };

        result = new Iso286FitResult(
            Code: canonical,
            IsHole: isHole,
            Letter: letter,
            Grade: grade,
            NominalMm: nominalMm,
            UpperDeviationMm: upperMm,
            LowerDeviationMm: lowerMm,
            UpperLimitMm: Math.Round(nominalMm + upperMm, 6),
            LowerLimitMm: Math.Round(nominalMm + lowerMm, 6),
            ToleranceWidthMm: widthMm,
            SizeBandLabel: StepLabels[step] + " mm",
            FitCategory: category);
        return true;
    }

    /// <summary>Looks up deviations scaled to the program's calibrated unit (mm / um / inch).</summary>
    public static bool TryLookupInUnit(double nominalInUnit, string? unit, string? code, out double upperDevInUnit, out double lowerDevInUnit, out Iso286FitResult? mmResult, out string error)
    {
        upperDevInUnit = 0;
        lowerDevInUnit = 0;
        mmResult = null;
        var normUnit = (unit ?? "mm").Trim().ToLowerInvariant();
        if (normUnit == "px")
        {
            error = "当前程序尚未标定（单位为 px），不能套用基于毫米 (mm) 的 ISO 286 孔轴公差。";
            return false;
        }
        var scale = ToleranceTableStore.UnitScaleFromMm(normUnit);
        var nominalMm = nominalInUnit / scale;
        if (!TryLookup(nominalMm, code, out mmResult, out error) || mmResult is null)
            return false;

        upperDevInUnit = Math.Round(mmResult.UpperDeviationMm * scale, 6);
        lowerDevInUnit = Math.Round(mmResult.LowerDeviationMm * scale, 6);
        return true;
    }
}
