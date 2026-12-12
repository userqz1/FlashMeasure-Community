using FlashMeasure.Core;
using Xunit;

namespace FlashMeasure.UnitTests;

public sealed class ToleranceAndFormulaTests
{
    [Theory]
    [InlineData("mm", 10.0, 0.2)]
    [InlineData("um", 10000.0, 200.0)]
    [InlineData("inch", 1.0, 0.2 / 25.4)]
    public void Iso2768Medium_AppliesCorrectUnitScaledTolerance(string unit, double nominal, double expectedTol)
    {
        var isoM = ToleranceTableStore.BuiltInPresets().First(p => p.Name.Contains("2768-m", StringComparison.OrdinalIgnoreCase));
        var prog = new MeasurementProgram { Calibration = new CalibrationSettings { Method = "affine", Unit = unit } };
        prog.Items.Add(new MeasurementItem { Id = "d1", Name = "孔径1", Kind = MeasurementKind.Circle, Nominal = nominal });

        var applied = ToleranceTableStore.ApplyToProgram(prog, null, isoM, overwriteExisting: true);

        Assert.Equal(1, applied);
        Assert.True(prog.Items[0].EvaluateTolerance);
        Assert.InRange(Math.Abs(prog.Items[0].UpperTolerance - expectedTol), 0, 1e-5);
        Assert.InRange(Math.Abs(prog.Items[0].LowerTolerance + expectedTol), 0, 1e-5);
    }

    [Fact]
    public void ApplyToProgram_WhenOverwriteFalse_PreservesExistingTolerances()
    {
        var isoF = ToleranceTableStore.BuiltInPresets().First(p => p.Name.Contains("2768-f", StringComparison.OrdinalIgnoreCase));
        var prog = new MeasurementProgram { Calibration = new CalibrationSettings { Method = "affine", Unit = "mm" } };
        prog.Items.Add(new MeasurementItem
        {
            Id = "d1", Name = "已有公差", Kind = MeasurementKind.Circle,
            Nominal = 10.0, EvaluateTolerance = true, LowerTolerance = -0.02, UpperTolerance = 0.05
        });
        prog.Items.Add(new MeasurementItem
        {
            Id = "d2", Name = "待套公差", Kind = MeasurementKind.Circle,
            Nominal = 10.0, EvaluateTolerance = false
        });

        var applied = ToleranceTableStore.ApplyToProgram(prog, null, isoF, overwriteExisting: false);

        Assert.Equal(1, applied);
        Assert.Equal(-0.02, prog.Items[0].LowerTolerance);
        Assert.Equal(0.05, prog.Items[0].UpperTolerance);
        Assert.True(prog.Items[1].EvaluateTolerance);
        Assert.Equal(0.1, prog.Items[1].UpperTolerance, 4);
    }

    [Fact]
    public void FormulaEvaluator_EvaluatesArithmeticFunctionsAndNamedReferences()
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["总长"] = 50.0,
            ["左宽"] = 12.5,
            ["右宽"] = 13.5
        };

        var refs = FormulaEvaluator.ExtractReferencedNames("(\"总长\" - (\"左宽\" + \"右宽\")) / 2 + sqrt(16)");
        Assert.Equal(["总长", "左宽", "右宽"], refs);

        var result = FormulaEvaluator.Evaluate("(\"总长\" - (\"左宽\" + \"右宽\")) / 2 + sqrt(16)", name => values[name]);
        Assert.Equal(16.0, result, 6);

        var extremum = FormulaEvaluator.Evaluate("max(\"左宽\", \"右宽\") - min(\"左宽\", \"右宽\") + abs(-2.5)", name => values[name]);
        Assert.Equal(3.5, extremum, 6);
    }

    [Fact]
    public void FormulaEvaluator_RejectsDivisionByZeroAndMalformedSyntax()
    {
        Assert.ThrowsAny<Exception>(() => FormulaEvaluator.Evaluate("10 / (5 - 5)", _ => 0));
        Assert.ThrowsAny<Exception>(() => FormulaEvaluator.ValidateSyntax("(\"A\" + )"));
        Assert.ThrowsAny<Exception>(() => FormulaEvaluator.ValidateSyntax(""));
    }

    [Fact]
    public void FormulaEvaluator_FlagsIncompatibleUnitsOnAddition_AllowsSameUnit()
    {
        var units = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["长度"] = "mm",
            ["夹角"] = "°",
            ["宽度"] = "mm",
            ["像素长"] = "px"
        };

        var sumUnit = FormulaEvaluator.ValidateUnitCompatibility("\"长度\" + \"宽度\"", n => units[n]);
        Assert.Equal("mm", sumUnit);

        var ratioUnit = FormulaEvaluator.ValidateUnitCompatibility("\"长度\" / \"宽度\"", n => units[n]);
        Assert.Null(ratioUnit);

        Assert.Throws<InvalidOperationException>(() =>
            FormulaEvaluator.ValidateUnitCompatibility("\"长度\" + \"夹角\"", n => units[n]));

        Assert.Throws<InvalidOperationException>(() =>
            FormulaEvaluator.ValidateUnitCompatibility("\"长度\" * \"像素长\"", n => units[n]));
    }

    [Fact]
    public void Iso2768Angular_UsesShorterSideLengthMm_NotAngleDegrees()
    {
        var isoM = ToleranceTableStore.BuiltInPresets().First(p => p.Name.Contains("2768-m", StringComparison.OrdinalIgnoreCase));
        var prog = new MeasurementProgram { Calibration = new CalibrationSettings { Method = "affine", Unit = "mm", ProjectiveMatrix = [0.1, 0, 0, 0, 0.1, 0, 0, 0, 1] } };
        var shortLine = new MeasurementItem { Id = "l1", Name = "短边", Kind = MeasurementKind.Line, Roi = new MeasurementRoi { X1 = 0, Y1 = 0, X2 = 50, Y2 = 0 } }; // 5 mm
        var longLine = new MeasurementItem { Id = "l2", Name = "长边", Kind = MeasurementKind.Line, Roi = new MeasurementRoi { X1 = 0, Y1 = 0, X2 = 0, Y2 = 800 } }; // 80 mm
        var angle90 = new MeasurementItem { Id = "a1", Name = "直角", Kind = MeasurementKind.Angle, ReferenceA = "l1", ReferenceB = "l2", Nominal = 90.0 };
        prog.Items.AddRange([shortLine, longLine, angle90]);

        var run = new RunResult
        {
            Unit = "mm",
            Items =
            [
                new ItemResult { ItemId = "l1", Name = "短边", Kind = MeasurementKind.Line, Value = 5.0, Unit = "mm", Verdict = "OK" },
                new ItemResult { ItemId = "l2", Name = "长边", Kind = MeasurementKind.Line, Value = 80.0, Unit = "mm", Verdict = "OK" },
                new ItemResult { ItemId = "a1", Name = "直角", Kind = MeasurementKind.Angle, Value = 90.0, Unit = "°", Verdict = "OK" }
            ]
        };

        var applied = ToleranceTableStore.ApplyToProgram(prog, run, isoM, overwriteExisting: true);
        Assert.Equal(1, applied);
        // ISO 2768-1 Table 3: shorter side = 5 mm (<= 10 mm) => ±1.0° (NOT ±0.33° from mistakenly passing 90°!)
        Assert.Equal(1.0, angle90.UpperTolerance, 4);
        Assert.Equal(-1.0, angle90.LowerTolerance, 4);

        // Now both sides >= 80 mm (50..120 mm band) => ±0.33°
        run.Items[0].Value = 80.0;
        ToleranceTableStore.ApplyToProgram(prog, run, isoM, overwriteExisting: true);
        Assert.Equal(0.33, angle90.UpperTolerance, 4);
    }

    [Theory]
    [InlineData(10.0, "H7", 0.015, 0.000)]
    [InlineData(12.0, "H7", 0.018, 0.000)]
    [InlineData(12.0, "G7", 0.024, 0.006)]
    [InlineData(12.0, "F7", 0.034, 0.016)]
    [InlineData(12.0, "E8", 0.059, 0.032)]
    [InlineData(12.0, "D9", 0.093, 0.050)]
    [InlineData(12.0, "JS7", 0.009, -0.009)]
    [InlineData(12.0, "K7", 0.006, -0.012)]
    [InlineData(12.0, "M7", 0.000, -0.018)]
    [InlineData(12.0, "N7", -0.005, -0.023)]
    [InlineData(12.0, "P7", -0.011, -0.029)]
    [InlineData(3.0, "K7", 0.000, -0.010)]
    [InlineData(3.0, "M7", -0.002, -0.012)]
    [InlineData(3.0, "N7", -0.004, -0.014)]
    [InlineData(3.0, "P7", -0.006, -0.016)]
    [InlineData(20.0, "H8", 0.033, 0.000)]
    [InlineData(20.0, "JS7", 0.0105, -0.0105)]
    [InlineData(50.0, "H7", 0.025, 0.000)]
    [InlineData(100.0, "H7", 0.035, 0.000)]
    [InlineData(280.0, "M6", -0.009, -0.041)]
    [InlineData(500.0, "H7", 0.063, 0.000)]
    public void Iso286Fits_HoleCheckpoints_MatchIso286Part2(double nominalMm, string code, double expectedUpperMm, double expectedLowerMm)
    {
        Assert.True(Iso286Fits.TryLookup(nominalMm, code, out var res, out var err), err);
        Assert.NotNull(res);
        Assert.True(res!.IsHole);
        Assert.Equal(expectedUpperMm, res.UpperDeviationMm, 5);
        Assert.Equal(expectedLowerMm, res.LowerDeviationMm, 5);
        Assert.Equal(nominalMm + expectedUpperMm, res.UpperLimitMm, 5);
        Assert.Equal(nominalMm + expectedLowerMm, res.LowerLimitMm, 5);
    }

    [Theory]
    [InlineData(20.0, "h6", 0.000, -0.013)]
    [InlineData(20.0, "g6", -0.007, -0.020)]
    [InlineData(20.0, "f7", -0.020, -0.041)]
    [InlineData(20.0, "e8", -0.040, -0.073)]
    [InlineData(20.0, "d9", -0.065, -0.117)]
    [InlineData(20.0, "js6", 0.0065, -0.0065)]
    [InlineData(20.0, "k6", 0.015, 0.002)]
    [InlineData(20.0, "k8", 0.033, 0.000)]
    [InlineData(20.0, "m6", 0.021, 0.008)]
    [InlineData(20.0, "n6", 0.028, 0.015)]
    [InlineData(20.0, "p6", 0.035, 0.022)]
    [InlineData(12.0, "h6", 0.000, -0.011)]
    [InlineData(3.0, "f7", -0.006, -0.016)]
    [InlineData(3.0, "k6", 0.006, 0.000)]
    public void Iso286Fits_ShaftCheckpoints_MatchIso286Part2(double nominalMm, string code, double expectedUpperMm, double expectedLowerMm)
    {
        Assert.True(Iso286Fits.TryLookup(nominalMm, code, out var res, out var err), err);
        Assert.NotNull(res);
        Assert.False(res!.IsHole);
        Assert.Equal(expectedUpperMm, res.UpperDeviationMm, 5);
        Assert.Equal(expectedLowerMm, res.LowerDeviationMm, 5);
    }

    [Fact]
    public void Iso286Fits_UnitScalingAndValidationGuards_WorkCorrectly()
    {
        // um scaling: 12000 um == 12 mm -> H7 = +18 / 0 um
        Assert.True(Iso286Fits.TryLookupInUnit(12000.0, "um", "H7", out var upUm, out var loUm, out _, out var errUm), errUm);
        Assert.Equal(18.0, upUm, 4);
        Assert.Equal(0.0, loUm, 4);

        // inch scaling: 20 mm / 25.4 -> g6 = -0.007 / -0.020 mm converted to inch
        Assert.True(Iso286Fits.TryLookupInUnit(20.0 / 25.4, "inch", "g6", out var upIn, out var loIn, out _, out var errIn), errIn);
        Assert.Equal(-0.007 / 25.4, upIn, 5);
        Assert.Equal(-0.020 / 25.4, loIn, 5);

        // Uncalibrated px must be rejected
        Assert.False(Iso286Fits.TryLookupInUnit(100.0, "px", "H7", out _, out _, out _, out var errPx));
        Assert.Contains("px", errPx, StringComparison.OrdinalIgnoreCase);

        // Out-of-range nominal & invalid codes rejected; technician shorthand "Js7" accepted as Hole JS7
        Assert.False(Iso286Fits.TryLookup(550.0, "H7", out _, out _));
        Assert.False(Iso286Fits.TryLookup(0.0, "H7", out _, out _));
        Assert.False(Iso286Fits.TryLookup(20.0, "Z7", out _, out _));
        Assert.False(Iso286Fits.TryLookup(20.0, "H99", out _, out _));
        Assert.False(Iso286Fits.TryLookup(20.0, "jS7", out _, out _));
        Assert.True(Iso286Fits.TryLookup(20.0, "Js7", out var jsShort, out _));
        Assert.True(jsShort!.IsHole && jsShort.Code == "JS7");
    }

    [Fact]
    public void Iso2768Part2_TablesAndApplyToProgram_MatchStandardAndPreserveSaveLoad()
    {
        Assert.Equal(0.02, Iso2768Part2.LookupStraightness(8, "H"), 5);
        Assert.Equal(0.10, Iso2768Part2.LookupStraightness(50, "H"), 5);
        Assert.Equal(0.20, Iso2768Part2.LookupStraightness(50, "K"), 5);
        Assert.Equal(0.40, Iso2768Part2.LookupStraightness(50, "L"), 5);
        Assert.Equal(0.40, Iso2768Part2.LookupPerpendicularity(80, "K"), 5);
        Assert.Equal(0.60, Iso2768Part2.LookupPerpendicularity(150, "K"), 5);
        Assert.Equal(0.60, Iso2768Part2.LookupSymmetry(150, "K"), 5);
        Assert.Equal(0.80, Iso2768Part2.LookupSymmetry(500, "K"), 5);
        Assert.Equal(0.10, Iso2768Part2.LookupCircularRunout("H"), 5);
        Assert.Equal(0.20, Iso2768Part2.LookupCircularRunout("K"), 5);
        Assert.Equal(0.50, Iso2768Part2.LookupCircularRunout("L"), 5);
        // Position / Profile not governed by ISO 2768-2
        Assert.Equal(0.0, Iso2768Part2.LookupGeometric(MeasurementKind.Position, 50, "K"), 5);
        Assert.Equal(0.0, Iso2768Part2.LookupGeometric(MeasurementKind.Profile, 50, "K"), 5);

        // Apply ISO 2768-mK to a calibrated program with GD&T items
        var isoMk = ToleranceTableStore.BuiltInPresets().First(p => p.Name.Contains("2768-m", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("K", isoMk.GeometricClass);

        var prog = new MeasurementProgram { Calibration = new CalibrationSettings { Method = "affine", Unit = "mm", ProjectiveMatrix = [0.1, 0, 0, 0, 0.1, 0, 0, 0, 1] } };
        var circleH7 = new MeasurementItem
        {
            Id = "c_h7", Name = "精孔25", Kind = MeasurementKind.Circle,
            Nominal = 25.0, EvaluateTolerance = true, LowerTolerance = 0.0, UpperTolerance = 0.021 // H7
        };
        var circleGeneral = new MeasurementItem { Id = "c_gen", Name = "一般圆50", Kind = MeasurementKind.Circle, Nominal = 50.0, EvaluateTolerance = false };
        var line80 = new MeasurementItem { Id = "l80", Name = "短边80", Kind = MeasurementKind.Line, Roi = new MeasurementRoi { X1 = 0, Y1 = 0, X2 = 800, Y2 = 0 } };
        var line150 = new MeasurementItem { Id = "l150", Name = "长边150", Kind = MeasurementKind.Line, Roi = new MeasurementRoi { X1 = 0, Y1 = 0, X2 = 0, Y2 = 1500 } };
        var straight = new MeasurementItem { Id = "g_str", Name = "直线度", Kind = MeasurementKind.Straightness, ReferenceA = "l80", EvaluateTolerance = false };
        var circH7 = new MeasurementItem { Id = "g_ch7", Name = "精孔圆度", Kind = MeasurementKind.Circularity, ReferenceA = "c_h7", EvaluateTolerance = false };
        var circGen = new MeasurementItem { Id = "g_cgen", Name = "一般圆度", Kind = MeasurementKind.Circularity, ReferenceA = "c_gen", EvaluateTolerance = false };
        var perp = new MeasurementItem { Id = "g_perp", Name = "垂直度", Kind = MeasurementKind.Perpendicularity, ReferenceA = "l80", ReferenceB = "l150", EvaluateTolerance = false };
        var conc = new MeasurementItem { Id = "g_conc", Name = "同心度", Kind = MeasurementKind.Concentricity, ReferenceA = "c_h7", ReferenceB = "c_gen", EvaluateTolerance = false };
        var sym = new MeasurementItem { Id = "g_sym", Name = "对称度", Kind = MeasurementKind.Symmetry, ReferenceA = "l80", ReferenceB = "l150", EvaluateTolerance = false };
        var para = new MeasurementItem { Id = "g_para", Name = "平行度", Kind = MeasurementKind.Parallelism, ReferenceA = "l80", ReferenceB = "l150", EvaluateTolerance = false };
        var pos = new MeasurementItem { Id = "g_pos", Name = "位置度", Kind = MeasurementKind.Position, ReferenceA = "c_h7", EvaluateTolerance = false };
        prog.Items.AddRange([circleH7, circleGeneral, line80, line150, straight, circH7, circGen, perp, conc, sym, para, pos]);

        var run = new RunResult
        {
            Unit = "mm",
            Items =
            [
                new ItemResult { ItemId = "c_h7", Name = "精孔25", Kind = MeasurementKind.Circle, Value = 25.0, Unit = "mm", Verdict = "OK" },
                new ItemResult { ItemId = "c_gen", Name = "一般圆50", Kind = MeasurementKind.Circle, Value = 50.0, Unit = "mm", Verdict = "OK" },
                new ItemResult { ItemId = "l80", Name = "短边80", Kind = MeasurementKind.Line, Value = 80.0, Unit = "mm", Verdict = "OK" },
                new ItemResult { ItemId = "l150", Name = "长边150", Kind = MeasurementKind.Line, Value = 150.0, Unit = "mm", Verdict = "OK" }
            ]
        };

        // overwriteExisting: false preserves circleH7 (+0.021 / 0) and applies ISO 2768-mK to all 8 unset items (circleGeneral + 7 GD&T items; Position excluded!)
        var applied = ToleranceTableStore.ApplyToProgram(prog, run, isoMk, overwriteExisting: false);
        Assert.Equal(8, applied);
        Assert.Equal(0.30, circleGeneral.UpperTolerance, 4);
        Assert.Equal(0.20, straight.UpperTolerance, 4); // 80 mm -> K straightness = 0.20
        Assert.False(straight.EvaluateLowerTolerance);
        Assert.Equal(0.021, circH7.UpperTolerance, 4); // ISO 2768-2 Cl.5.2 Ex.2: capped by Ø25 H7 diameter tolerance 0.021!
        Assert.Equal(0.20, circGen.UpperTolerance, 4); // ISO 2768-2 Cl.5.2: min(2*0.30=0.60, runout K=0.20) = 0.20!
        Assert.Equal(0.40, perp.UpperTolerance, 4);    // shorter side 80 mm -> K perpendicularity = 0.40
        Assert.Equal(0.20, conc.UpperTolerance, 4);    // K circular runout = 0.20
        Assert.Equal(0.60, sym.UpperTolerance, 4);     // longer feature 150 mm -> K symmetry = 0.60
        Assert.Equal(0.40, para.UpperTolerance, 4);    // longer line 150 mm -> K straightness = 0.40
        Assert.False(pos.EvaluateTolerance);           // Position is NOT governed by ISO 2768-2

        // Save/Load round-trip of GeometricClass
        var tmp = Path.Combine(Path.GetTempPath(), $"fm_iso2768_test_{Guid.NewGuid():N}.fmtol");
        try
        {
            ToleranceTableStore.Save(isoMk, tmp);
            var reloaded = ToleranceTableStore.Load(tmp);
            Assert.Equal("K", reloaded.GeometricClass);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
