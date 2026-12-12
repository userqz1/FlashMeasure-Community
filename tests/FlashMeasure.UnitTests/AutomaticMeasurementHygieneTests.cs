using FlashMeasure.Core;
using Xunit;

namespace FlashMeasure.UnitTests;

public sealed class AutomaticMeasurementHygieneTests
{
    [Fact]
    public void MergeAutomaticCollinearLines_UnitesNotchedFragmentsAndTracksGap()
    {
        // Two 120 px collinear top-edge fragments separated by a 24 px notch (X=240..264)
        var raw = new List<SmartSnapLine>
        {
            new(120, 90, 240, 90, 120, Polarity: "positive", SuggestedSearchWidth: 8.0),
            new(264, 90.2, 384, 90.1, 120, Polarity: "positive", SuggestedSearchWidth: 8.0)
        };

        var merged = MeasurementEngine.MergeAutomaticCollinearLines(raw, 0, 0, 560, 420, minLineLength: 60, maxLines: 16);

        Assert.Single(merged);
        var top = merged[0];
        Assert.InRange(top.Length, 260, 268);
        Assert.Equal(2, top.CoveredIntervals.Count);

        // Building inset ROI emits an automatic exclusion mask over the 24 px interior notch
        var (roi, masks) = MeasurementEngine.BuildInsetLineRoiAndGapMasks(top, [], merged, 8.0, 0, 0, 560, 420);
        Assert.NotNull(roi);
        Assert.Single(masks);
        Assert.InRange(masks[0].X1, 235, 245);
        Assert.InRange(masks[0].X2, 260, 270);
    }

    [Fact]
    public void MergeAutomaticCollinearLines_RejectsOppositePolarityAndHugeGaps()
    {
        var oppositePolarity = new List<SmartSnapLine>
        {
            new(100, 100, 200, 100, 100, Polarity: "positive", SuggestedSearchWidth: 8.0),
            new(212, 100, 312, 100, 100, Polarity: "negative", SuggestedSearchWidth: 8.0)
        };
        var oppRes = MeasurementEngine.MergeAutomaticCollinearLines(oppositePolarity, 0, 0, 500, 300, minLineLength: 60, maxLines: 16);
        Assert.Equal(2, oppRes.Count);

        var hugeGap = new List<SmartSnapLine>
        {
            new(50, 100, 130, 100, 80, Polarity: "positive", SuggestedSearchWidth: 8.0),
            new(260, 100, 340, 100, 80, Polarity: "positive", SuggestedSearchWidth: 8.0) // 130 px gap > 64 px limit
        };
        var gapRes = MeasurementEngine.MergeAutomaticCollinearLines(hugeGap, 0, 0, 500, 300, minLineLength: 60, maxLines: 16);
        Assert.Equal(2, gapRes.Count);
    }

    [Fact]
    public void BuildInsetLineRoiAndGapMasks_TrimsBackAwayFromCornerFilletArcsAndChamfers()
    {
        // Horizontal bottom edge spanning X=138..422 (284 px) touching R=28 corner fillets at both ends
        var line = new MeasurementEngine.AutoLineCandidate
        {
            X1 = 138, Y1 = 330, X2 = 422, Y2 = 330,
            Polarity = "positive", SuggestedSearchWidth = 8.0,
            CoveredIntervals = [(0, 284)]
        };
        var arcs = new List<SmartSnapCircle>
        {
            new(138, 302, 28, IsClosed: false, StartAngleDegrees: 180, EndAngleDegrees: 270), // bottom-left R=28 meets (138,330)
            new(422, 302, 28, IsClosed: false, StartAngleDegrees: 270, EndAngleDegrees: 360)  // bottom-right R=28 meets (422,330)
        };

        var (roi, masks) = MeasurementEngine.BuildInsetLineRoiAndGapMasks(line, arcs, [line], 8.0, 0, 0, 560, 420);

        Assert.NotNull(roi);
        Assert.Empty(masks);
        // Fillet inset = clamp(28*0.28 + 4, 8, 24) = 11.84 px on each side -> ROI stays strictly inside flat zone
        Assert.True(roi!.X1 >= 149.0, $"Expected left end trimmed away from R=28 arc: X1={roi.X1}");
        Assert.True(roi.X2 <= 411.0, $"Expected right end trimmed away from R=28 arc: X2={roi.X2}");
        Assert.True(roi.X2 - roi.X1 >= 250.0, "Core measurement span must remain strong");
    }

    [Fact]
    public void BuildInsetLineRoiAndGapMasks_PreservesMinimumCoreSpanOnShortEdges()
    {
        var shortLine = new MeasurementEngine.AutoLineCandidate
        {
            X1 = 100, Y1 = 100, X2 = 136, Y2 = 100, // 36 px short straight edge
            Polarity = "all", SuggestedSearchWidth = 8.0,
            CoveredIntervals = [(0, 36)]
        };
        var chamferLeft = new MeasurementEngine.AutoLineCandidate
        {
            X1 = 80, Y1 = 120, X2 = 100, Y2 = 100,
            CoveredIntervals = [(0, 28.28)]
        };
        var chamferRight = new MeasurementEngine.AutoLineCandidate
        {
            X1 = 136, Y1 = 100, X2 = 156, Y2 = 120,
            CoveredIntervals = [(0, 28.28)]
        };

        var (roi, _) = MeasurementEngine.BuildInsetLineRoiAndGapMasks(shortLine, [], [shortLine, chamferLeft, chamferRight], 8.0, 0, 0, 300, 300);

        Assert.NotNull(roi);
        var span = double.Hypot(roi!.X2 - roi.X1, roi.Y2 - roi.Y1);
        Assert.True(span >= 17.9, $"Short edge must retain >= 18 px core span, got {span:0.##}");
        Assert.True(roi.X1 > 100.0 && roi.X2 < 136.0, "Both ends must still inset inward from chamfers");
    }

    [Fact]
    public void SelectCleanCirclePitchPairs_2x4Grid_ProducesExact10OrthogonalEdgesZeroDiagonals()
    {
        var circles = new List<ItemResult>();
        double[] xs = [155, 265, 375, 485];
        double[] ys = [165, 315];
        var id = 1;
        foreach (var y in ys)
            foreach (var x in xs)
                circles.Add(new ItemResult { ItemId = $"c-{id++}", Kind = MeasurementKind.Circle, Geometry = [new(x, y)], Radius = 22 });

        var pairs = MeasurementEngine.SelectCleanCirclePitchPairs(circles, maxPairs: 12);

        // 2x4 grid has 6 horizontal (110 px) + 4 vertical (150 px) = 10 orthogonal edges; zero 186 px diagonals!
        Assert.Equal(10, pairs.Count);
        foreach (var (i, j) in pairs)
        {
            var a = circles[i].Geometry[0];
            var b = circles[j].Geometry[0];
            var isHoriz = Math.Abs(a.Y - b.Y) < 1e-6 && Math.Abs(Math.Abs(a.X - b.X) - 110.0) < 1e-6;
            var isVert = Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(Math.Abs(a.Y - b.Y) - 150.0) < 1e-6;
            Assert.True(isHoriz || isVert, $"Unexpected diagonal pair ({a.X},{a.Y}) -> ({b.X},{b.Y})");
        }
    }

    [Fact]
    public void SelectCleanCirclePitchPairs_SmallPartsTwoOrThreeHoles_KeepAllPairs()
    {
        var threeHoles = new List<ItemResult>
        {
            new() { ItemId = "c1", Kind = MeasurementKind.Circle, Geometry = [new(100, 100)], Radius = 15 },
            new() { ItemId = "c2", Kind = MeasurementKind.Circle, Geometry = [new(200, 100)], Radius = 15 },
            new() { ItemId = "c3", Kind = MeasurementKind.Circle, Geometry = [new(150, 180)], Radius = 15 }
        };
        var pairs3 = MeasurementEngine.SelectCleanCirclePitchPairs(threeHoles, maxPairs: 12);
        Assert.Equal(3, pairs3.Count);

        var pairs2 = MeasurementEngine.SelectCleanCirclePitchPairs(threeHoles.Take(2).ToList(), maxPairs: 12);
        Assert.Single(pairs2);
    }
}
