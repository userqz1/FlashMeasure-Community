using FlashMeasure.Core;
using Xunit;

namespace FlashMeasure.UnitTests;

public sealed class GeometryAndGdtMathTests
{
    [Fact]
    public void GdtMaterialConditionBonus_MmcInternalHole_ExpandsUpperLimitCorrectly()
    {
        // Internal hole: nominal 10.0 [-0.1, +0.2] => MMC = 9.9, actual = 10.15 => bonus = +0.25
        var prog = new MeasurementProgram
        {
            Items =
            [
                new MeasurementItem
                {
                    Id = "hole-1", Name = "内孔1", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    Nominal = 10.0, LowerTolerance = -0.1, UpperTolerance = 0.2, EvaluateTolerance = true
                },
                new MeasurementItem
                {
                    Id = "pos-1", Name = "位置度1", Kind = MeasurementKind.Position, ReferenceA = "hole-1",
                    MaterialCondition = "MMC", MaterialFeatureType = "internal", SizeReferenceId = "hole-1",
                    UpperTolerance = 0.10, EvaluateTolerance = true
                }
            ]
        };
        var run = new RunResult
        {
            Unit = "mm",
            Items =
            [
                new ItemResult
                {
                    ItemId = "hole-1", Name = "内孔1", Kind = MeasurementKind.Circle,
                    Value = 10.15, Unit = "mm", Verdict = "OK",
                    LowerLimit = 9.9, UpperLimit = 10.2, HasLowerLimit = true, HasUpperLimit = true
                }
            ]
        };
        var posRes = new ItemResult
        {
            ItemId = "pos-1", Name = "位置度1", Kind = MeasurementKind.Position,
            Value = 0.22, Unit = "mm", Verdict = "OK",
            UpperLimit = 0.10, HasUpperLimit = true
        };

        MeasurementEngine.ApplyMaterialConditionBonus(prog, run, prog.Items[1], posRes);

        Assert.Equal(0.35, posRes.UpperLimit, 4);
        Assert.Contains("MMC Ⓜ", posRes.EvaluationMethod, StringComparison.Ordinal);
    }

    [Fact]
    public void GdtMaterialConditionBonus_MmcExternalShaft_ExpandsUpperLimitFromUpperSizeLimit()
    {
        // External shaft: nominal 10.0 [-0.2, +0.1] => MMC = 10.1, actual = 9.95 => bonus = +0.15
        var prog = new MeasurementProgram
        {
            Items =
            [
                new MeasurementItem
                {
                    Id = "shaft-1", Name = "外轴1", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    Nominal = 10.0, LowerTolerance = -0.2, UpperTolerance = 0.1, EvaluateTolerance = true
                },
                new MeasurementItem
                {
                    Id = "pos-1", Name = "位置度1", Kind = MeasurementKind.Position, ReferenceA = "shaft-1",
                    MaterialCondition = "MMC", MaterialFeatureType = "external", SizeReferenceId = "shaft-1",
                    UpperTolerance = 0.08, EvaluateTolerance = true
                }
            ]
        };
        var run = new RunResult
        {
            Unit = "mm",
            Items =
            [
                new ItemResult
                {
                    ItemId = "shaft-1", Name = "外轴1", Kind = MeasurementKind.Circle,
                    Value = 9.95, Unit = "mm", Verdict = "OK",
                    LowerLimit = 9.8, UpperLimit = 10.1, HasLowerLimit = true, HasUpperLimit = true
                }
            ]
        };
        var posRes = new ItemResult
        {
            ItemId = "pos-1", Name = "位置度1", Kind = MeasurementKind.Position,
            Value = 0.15, Unit = "mm", Verdict = "OK",
            UpperLimit = 0.08, HasUpperLimit = true
        };

        MeasurementEngine.ApplyMaterialConditionBonus(prog, run, prog.Items[1], posRes);

        Assert.Equal(0.23, posRes.UpperLimit, 4);
    }

    [Fact]
    public void ArrayCopyService_CalibratedLinearCopyAndHorizontalMirror_PreservesWorldTargetsAndNormals()
    {
        var prog = new MeasurementProgram
        {
            Calibration = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", ImageWidth = 600, ImageHeight = 400,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(5.0, 0), new(0, 5.0)] // 0.05 mm/px
            },
            Items =
            [
                new MeasurementItem { Id = "c1", Name = "孔1", Kind = MeasurementKind.Circle, Roi = new() { CenterX = 200, CenterY = 100, Radius = 20 } },
                new MeasurementItem { Id = "p1", Name = "位置度1", Kind = MeasurementKind.Position, ReferenceA = "c1", TargetX = 10.0, TargetY = 5.0 },
                new MeasurementItem { Id = "l1", Name = "竖直边", Kind = MeasurementKind.Line, EdgeTransition = "positive", Roi = new() { X1 = 100, Y1 = 80, X2 = 100, Y2 = 200, SearchWidth = 10 } },
                new MeasurementItem { Id = "e1", Name = "最左点", Kind = MeasurementKind.ExtremePoint, ValueMode = "left", Roi = new() { X1 = 80, Y1 = 80, X2 = 140, Y2 = 160 } }
            ]
        };

        var linClones = ArrayCopyService.LinearArrayCopy(prog, ["p1"], stepX: 100.0, stepY: 40.0, countX: 2, countY: 1);
        var clonedPos = linClones.Single(i => i.Kind == MeasurementKind.Position);
        Assert.Equal(15.0, clonedPos.TargetX, 5);
        Assert.Equal(5.0, clonedPos.TargetY, 5);

        var mirClones = ArrayCopyService.MirrorCopy(prog, ["l1", "e1", "p1"], horizontal: true, axisCoord: 300.0);
        var mirLine = mirClones.Single(i => i.Kind == MeasurementKind.Line);
        var mirEp = mirClones.Single(i => i.Kind == MeasurementKind.ExtremePoint);
        var mirPos = mirClones.Single(i => i.Kind == MeasurementKind.Position);

        // Original normal N=(-dy,dx)=(-120,0) -> mirrored across X=300 must flip endpoints so N'=(+120,0)
        Assert.True(-(mirLine.Roi.Y2 - mirLine.Roi.Y1) > 0);
        Assert.Equal("right", mirEp.ValueMode);
        Assert.Equal(20.0, mirPos.TargetX, 5);
        Assert.Equal(5.0, mirPos.TargetY, 5);
    }

    [Fact]
    public void ProductionStatistics_ComputesAccurateTwoSidedCpCpk_AndOneSidedGdtCpk()
    {
        double[] samples = [9.98, 10.00, 10.02, 9.99, 10.01, 10.00, 9.99, 10.01];
        var records = samples.Select((v, idx) => new ProductionRecord(
            $"rec-{idx}.json",
            new RunResult
            {
                ProgramName = "测试程序",
                Verdict = "OK",
                Unit = "mm",
                Timestamp = new DateTime(2026, 12, 1, 8, 0, idx),
                Items =
                [
                    new ItemResult
                    {
                        ItemId = "d1", Name = "孔径", Kind = MeasurementKind.Circle,
                        Value = v, Unit = "mm", Verdict = "OK",
                        Nominal = 10.0, LowerLimit = 9.90, UpperLimit = 10.10,
                        HasLowerLimit = true, HasUpperLimit = true
                    },
                    new ItemResult
                    {
                        ItemId = "r1", Name = "真圆度", Kind = MeasurementKind.Circularity,
                        Value = 0.010 + (idx % 3) * 0.002, Unit = "mm", Verdict = "OK",
                        Nominal = 0.0, LowerLimit = 0.0, UpperLimit = 0.050,
                        HasLowerLimit = false, HasUpperLimit = true
                    }
                ]
            })).ToList();

        var twoSided = ProductionStatistics.Analyze(records, "d1");
        Assert.Equal(8, twoSided.Valid);
        Assert.Equal(10.0, twoSided.Mean!.Value, 4);
        Assert.NotNull(twoSided.Cp);
        Assert.NotNull(twoSided.Cpk);
        Assert.True(twoSided.Cp > 2.0 && twoSided.Cpk > 2.0);

        var oneSided = ProductionStatistics.Analyze(records, "r1");
        Assert.Equal(8, oneSided.Valid);
        Assert.Null(oneSided.Cp); // One-sided tolerance has no Cp, only one-sided Cpk (= Cpu)
        Assert.NotNull(oneSided.Cpk);
        Assert.True(oneSided.Cpk > 3.0);
    }

    [Fact]
    public void TransformedMaskQuad_HitsPointsAccuratelyAfter90DegreeRotation()
    {
        var item = new MeasurementItem
        {
            Masks = [new MaskRect { X1 = 10, Y1 = 20, X2 = 30, Y2 = 40 }]
        };
        // 90° CCW rotation around origin: (x, y) -> (-y, x) => rect maps to [-40..-20, 10..30]
        var quads = MeasurementEngine.BuildTransformedMasks(item, (x, y) => new ImagePoint(-y, x));

        Assert.Single(quads);
        Assert.True(MeasurementEngine.IsPointMasked(new ImagePoint(-30, 20), quads));
        Assert.False(MeasurementEngine.IsPointMasked(new ImagePoint(20, 30), quads));
    }

    [Fact]
    public void MeasurementCatalog_ClassifiesReferenceAndGdtKindsAccurately()
    {
        Assert.True(MeasurementCatalog.IsGeometricTolerance(MeasurementKind.Circularity));
        Assert.True(MeasurementCatalog.IsGeometricTolerance(MeasurementKind.Position));
        Assert.False(MeasurementCatalog.IsGeometricTolerance(MeasurementKind.Distance));

        Assert.True(MeasurementCatalog.IsReferenceItem(new MeasurementItem { Kind = MeasurementKind.TangentCircle }));
        Assert.True(MeasurementCatalog.IsReferenceItem(new MeasurementItem { Kind = MeasurementKind.Midpoint }));
        Assert.False(MeasurementCatalog.IsReferenceItem(new MeasurementItem { Kind = MeasurementKind.Circle }));
        Assert.False(MeasurementCatalog.IsReferenceItem(new MeasurementItem { Kind = MeasurementKind.Line, ManualMeasurement = true }));
    }
}
