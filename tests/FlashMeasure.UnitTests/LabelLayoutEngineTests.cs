using FlashMeasure.Core;
using Xunit;

namespace FlashMeasure.UnitTests;

public sealed class LabelLayoutEngineTests
{
    [Fact]
    public void DenseOverviewScene_PlacesLabelsOnPeripheralRails_WithZeroOverlapAndClearWorkpiece()
    {
        var bounds = new LayoutRect(6, 6, 988, 688);
        var workFootprints = new List<LayoutRect>
        {
            new(240, 160, 520, 360) // Workpiece sits cleanly in the center with ample margins on all 4 sides
        };

        var items = new List<LabelLayoutItem>();
        // 20 labels distributed around an 8-hole plate inside (240..760, 160..520)
        double[] xs = [300, 420, 540, 660];
        double[] ys = [230, 340, 450];
        var idx = 0;
        foreach (var y in ys)
        {
            foreach (var x in xs)
            {
                items.Add(new LabelLayoutItem(idx++, 135, 22, new(x + 8, y - 16), new(x, y), false, default, false));
            }
        }
        for (var k = 0; k < 8; k++)
        {
            var x = 280 + k * 60;
            var y = (k % 2 == 0) ? 200 : 480;
            items.Add(new LabelLayoutItem(idx++, 140, 22, new(x + 6, y - 14), new(x, y), false, default, false));
        }

        var placements = LabelLayoutEngine.LayoutBatch(bounds, items, workFootprints, isZoomed: false);

        Assert.Equal(items.Count, placements.Count);
        for (var i = 0; i < placements.Count; i++)
        {
            Assert.True(bounds.Contains(placements[i].Bounds), $"Label {i} clipped outside viewport: {placements[i].Bounds}");
            for (var j = i + 1; j < placements.Count; j++)
            {
                var inter = LayoutRect.Intersect(placements[i].Bounds, placements[j].Bounds);
                Assert.True(inter.IsEmpty || inter.Width <= 0.5 || inter.Height <= 0.5,
                    $"Overlap between label {i} ({placements[i].Bounds}) and {j} ({placements[j].Bounds})");
            }
        }

        // Almost all labels must sit outside the inner workpiece core
        var innerCore = new LayoutRect(260, 180, 480, 320);
        var clearCount = placements.Count(p => !p.Bounds.IntersectsWith(innerCore));
        Assert.True(clearCount >= items.Count - 2, $"Expected peripheral rail placement outside workpiece core, got {clearCount}/{items.Count}");
    }

    [Fact]
    public void ZoomedSingleHoleCluster_SixSharedAnchorLabels_FanOutWithZeroOverlapAndClearHoleCenter()
    {
        var bounds = new LayoutRect(6, 6, 628, 468);
        var holeCenter = new LayoutPoint(320, 200);
        var holeKeepouts = new List<LayoutRect> { new(275, 155, 90, 90) };

        var items = Enumerable.Range(0, 6)
            .Select(i => new LabelLayoutItem(i, 145, 22, new(320, 195), holeCenter, false, default, i == 0))
            .ToList();

        var placements = LabelLayoutEngine.LayoutBatch(bounds, items, geometryFootprints: null, extraKeepouts: holeKeepouts, isZoomed: true);

        Assert.Equal(6, placements.Count);
        for (var i = 0; i < placements.Count; i++)
        {
            Assert.True(bounds.Contains(placements[i].Bounds));
            Assert.False(placements[i].Bounds.Contains(holeCenter), $"Label {i} buried hole center");
            for (var j = i + 1; j < placements.Count; j++)
            {
                var inter = LayoutRect.Intersect(placements[i].Bounds, placements[j].Bounds);
                Assert.True(inter.IsEmpty || inter.Width <= 0.5 || inter.Height <= 0.5);
            }
        }
    }

    [Fact]
    public void ZoomedView_CullsOffScreenAutoLabels_WhilePreservingSelectedAndPinnedLabels()
    {
        var bounds = new LayoutRect(6, 6, 600, 400);
        var items = new List<LabelLayoutItem>
        {
            new(0, 120, 22, new(200, 200), new(200, 200), IsPinned: false, default, IsSelected: false),          // on-screen
            new(1, 120, 22, new(200, -120), new(200, -120), IsPinned: false, default, IsSelected: false),        // off-screen auto -> MUST cull
            new(2, 120, 22, new(200, -120), new(200, -120), IsPinned: false, default, IsSelected: true),         // off-screen selected -> keep
            new(3, 120, 22, new(900, 200), new(900, 200), IsPinned: true, new(450, 180), IsSelected: false),     // off-screen pinned -> keep
        };

        var placements = LabelLayoutEngine.LayoutBatch(bounds, items, isZoomed: true);
        var keptIndices = placements.Select(p => p.Index).ToHashSet();

        Assert.Contains(0, keptIndices);
        Assert.DoesNotContain(1, keptIndices);
        Assert.Contains(2, keptIndices);
        Assert.Contains(3, keptIndices);
        Assert.All(placements, p => Assert.True(bounds.Contains(p.Bounds)));
    }

    [Fact]
    public void PinnedUserDraggedLabel_IsReservedFirst_AutoLabelsNeverCoverIt()
    {
        var bounds = new LayoutRect(6, 6, 600, 400);
        var pinnedPos = new LayoutPoint(220, 180);
        var items = new List<LabelLayoutItem>
        {
            // Auto label comes BEFORE pinned label in original list and wants the exact same spot
            new(0, 130, 22, pinnedPos, new(220, 190), IsPinned: false, default, IsSelected: false),
            new(1, 130, 22, new(100, 100), new(200, 180), IsPinned: true, pinnedPos, IsSelected: false)
        };

        var placements = LabelLayoutEngine.LayoutBatch(bounds, items, isZoomed: false);
        var autoRect = placements.Single(p => p.Index == 0).Bounds;
        var pinnedRect = placements.Single(p => p.Index == 1).Bounds;

        Assert.Equal(pinnedPos.X, pinnedRect.X, 4);
        Assert.Equal(pinnedPos.Y, pinnedRect.Y, 4);
        Assert.False(autoRect.IntersectsWith(pinnedRect));
    }

    [Fact]
    public void PlaceSingle_UsedByReportRenderer_ResolvesStackedCollisionsCleanly()
    {
        var bounds = new LayoutRect(8, 42, 784, 550);
        var occupied = new List<LayoutRect>();

        for (var i = 0; i < 10; i++)
        {
            var pref = new LayoutRect(300, 250, 140, 24);
            var placed = LabelLayoutEngine.PlaceSingle(pref, bounds, occupied, featureAnchor: new(290, 262));
            Assert.True(bounds.Contains(placed));
            Assert.All(occupied, prev => Assert.False(prev.IntersectsWith(placed)));
            occupied.Add(placed);
        }
    }

    [Fact]
    public void FourItemOverviewScene_KeepsLabelsOutsideWorkpieceEnvelope()
    {
        // Reproduces gallery-06a (4 items with strictly vertical/horizontal 0-width/0-height outer reference lines)
        var bounds = new LayoutRect(6, 6, 840, 620);
        var footprints = new List<LayoutRect>
        {
            new(120, 130, 560, 0),   // strictly horizontal top edge (Height = 0)
            new(120, 130, 0, 360),   // strictly vertical left edge (Width = 0)
            new(680, 130, 0, 360),   // strictly vertical right edge (Width = 0)
        };
        var items = new List<LabelLayoutItem>
        {
            new(0, 140, 22, new(140, 140), new(140, 140), false, default, false),
            new(1, 140, 22, new(660, 140), new(660, 140), false, default, false),
            new(2, 160, 22, new(360, 280), new(360, 280), false, default, false),
            new(3, 165, 22, new(530, 280), new(530, 280), false, default, false),
        };

        var placements = LabelLayoutEngine.LayoutBatch(bounds, items, footprints, isZoomed: false);
        Assert.Equal(4, placements.Count);
        var innerCore = new LayoutRect(150, 160, 500, 300);
        Assert.All(placements, p =>
        {
            Assert.True(bounds.Contains(p.Bounds));
            Assert.False(p.Bounds.IntersectsWith(innerCore), $"Label {p.Index} sat inside workpiece core: {p.Bounds}");
        });
    }

    [Fact]
    public void BottomRailNeighbors_SlideSideBySideBeforeStackingIntoSecondTier()
    {
        // Reproduces gallery-01-basic where two nearby bottom features previously stacked vertically so one leader stabbed through the other box
        var bounds = new LayoutRect(6, 6, 840, 620);
        var footprints = new List<LayoutRect> { new(160, 120, 520, 340) };
        var items = new List<LabelLayoutItem>
        {
            new(0, 150, 22, new(280, 440), new(340, 440), false, default, false),
            new(1, 150, 22, new(310, 445), new(370, 445), false, default, false),
        };

        var placements = LabelLayoutEngine.LayoutBatch(bounds, items, footprints, isZoomed: false);
        Assert.Equal(2, placements.Count);
        var r0 = placements[0].Bounds;
        var r1 = placements[1].Bounds;
        Assert.False(r0.IntersectsWith(r1));
        // Both boxes stay on the same primary bottom rail row instead of stacking behind each other
        Assert.True(Math.Abs(r0.Top - r1.Top) < 4.0, $"Expected side-by-side rail placement, got Y={r0.Top:0.#} vs {r1.Top:0.#}");
    }

    [Fact]
    public void MultiWorkpiecePoseBadges_ParticipateInLayoutWithoutOverlappingLabelsOrDimensionShaft()
    {
        var bounds = new LayoutRect(6, 6, 860, 560);
        var footprints = new List<LayoutRect>
        {
            new(90, 140, 290, 260),  // workpiece #1
            new(450, 140, 290, 260)  // workpiece #2
        };
        var dimShaftKeepouts = new List<LayoutRect>
        {
            new(220, 190, 28, 28), new(220, 256, 28, 28), new(220, 322, 28, 28),
            new(580, 190, 28, 28), new(580, 256, 28, 28), new(580, 322, 28, 28)
        };
        var items = new List<LabelLayoutItem>
        {
            // Pose badges #1 and #2 anchored at top of each workpiece
            new(0, 118, 20, new(160, 110), new(220, 140), false, default, false),
            new(1, 118, 20, new(520, 110), new(580, 140), false, default, false),
            // Measurement labels competing near the same top edges
            new(2, 160, 22, new(150, 118), new(220, 140), false, default, false),
            new(3, 160, 22, new(180, 120), new(250, 140), false, default, false),
            new(4, 160, 22, new(510, 118), new(580, 140), false, default, false),
            new(5, 160, 22, new(540, 120), new(610, 140), false, default, false)
        };

        var placements = LabelLayoutEngine.LayoutBatch(bounds, items, footprints, dimShaftKeepouts, isZoomed: false);
        Assert.Equal(items.Count, placements.Count);
        for (var i = 0; i < placements.Count; i++)
        {
            Assert.True(bounds.Contains(placements[i].Bounds));
            Assert.All(dimShaftKeepouts, ko => Assert.False(placements[i].Bounds.IntersectsWith(ko), $"Item {i} overlapped dimension shaft keepout {ko}"));
            for (var j = i + 1; j < placements.Count; j++)
            {
                var inter = LayoutRect.Intersect(placements[i].Bounds, placements[j].Bounds);
                Assert.True(inter.IsEmpty || inter.Width <= 0.5 || inter.Height <= 0.5,
                    $"Overlap between item {i} ({placements[i].Bounds}) and {j} ({placements[j].Bounds})");
            }
        }
    }

    [Fact]
    public void ThreadDualDisplayContours_ExportAsTwoSeparateDxfPolylines()
    {
        var run = new RunResult
        {
            Unit = "mm",
            Items =
            [
                new ItemResult
                {
                    ItemId = "t1",
                    Name = "螺纹大径1",
                    Kind = MeasurementKind.Thread,
                    Verdict = "OK",
                    Value = 10.0,
                    DisplayContours =
                    [
                        [new ImagePoint(10, 20), new ImagePoint(20, 10), new ImagePoint(30, 20)],
                        [new ImagePoint(10, 80), new ImagePoint(20, 90), new ImagePoint(30, 80)]
                    ]
                }
            ]
        };
        var tmp = Path.Combine(Path.GetTempPath(), $"fm_thread_dxf_{Guid.NewGuid():N}.dxf");
        try
        {
            var count = DxfExporter.ExportRunToDxf(run, null, tmp);
            Assert.Equal(2, count);
            var text = File.ReadAllText(tmp);
            Assert.Equal(2, text.Split("POLYLINE").Length - 1);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void TinyOrEmptyViewport_ReturnsEmptySafely()
    {
        var tiny = new LayoutRect(0, 0, 8, 8);
        var items = new List<LabelLayoutItem> { new(0, 100, 20, new(0, 0), new(4, 4), false, default, false) };
        Assert.Empty(LabelLayoutEngine.LayoutBatch(tiny, items));
        Assert.Empty(LabelLayoutEngine.LayoutBatch(new LayoutRect(0, 0, 400, 300), []));
    }
}
