using EdgeGrip.Core;

namespace EdgeGrip.Core.Tests;

public static class EdgeBrakeFilterTests
{
    [TestFact]
    public static void SlowMoveInEnterZone_AppliesProportionalBrakingWithSubPixelAccumulator()
    {
        var filter = new EdgeBrakeFilter();
        var settings = new AppSettings { EdgeBrakeEnabled = true, EdgeBrakeStrength = 0.45 };

        // Initial anchor
        var init = filter.FilterMove(new PointI(100, 300), isInEnterZone: true, isDragging: false, dpi: 96, timestampMs: 1000, settings);
        Assert.False(init.Applied);
        Assert.Equal(new PointI(100, 300), init.AdjustedCursor);

        // Simulate 20 physical +1px slow moves (100 dp/s < 900 dp/s).
        // Each OS event arrives relative to the current OS cursor position!
        PointI osCursor = new(100, 300);
        int appliedCount = 0;
        long t = 1000;
        for (int i = 0; i < 20; i++)
        {
            t += 10;
            var raw = new PointI(osCursor.X + 1, osCursor.Y);
            var res = filter.FilterMove(raw, isInEnterZone: true, isDragging: false, dpi: 96, timestampMs: t, settings);
            if (res.Applied)
            {
                appliedCount++;
                osCursor = res.AdjustedCursor;
            }
            else
            {
                osCursor = raw;
            }
        }

        // 20 * (1 - 0.45) = 11.0 px exact!
        Assert.Equal(111, osCursor.X);
        Assert.True(appliedCount > 0, "Expected braking to hold back sub-pixel frames.");
    }

    [TestFact]
    public static void NegativeDirectionAndReversal_SymmetricSubPixelAccumulation()
    {
        var filter = new EdgeBrakeFilter();
        var settings = new AppSettings { EdgeBrakeEnabled = true, EdgeBrakeStrength = 0.50 };

        PointI osCursor = new(200, 200);
        filter.FilterMove(osCursor, true, false, 96, 1000, settings);

        // 10 physical -1px moves at 50% brake -> exact -5px!
        long t = 1000;
        for (int i = 0; i < 10; i++)
        {
            t += 10;
            var raw = new PointI(osCursor.X - 1, osCursor.Y);
            var res = filter.FilterMove(raw, true, false, 96, t, settings);
            osCursor = res.Applied ? res.AdjustedCursor : raw;
        }
        Assert.Equal(195, osCursor.X);
    }

    [TestFact]
    public static void FastFlick_AtOrAbove900DpPerSec_Bypasses100Percent()
    {
        var filter = new EdgeBrakeFilter();
        var settings = new AppSettings { EdgeBrakeEnabled = true, EdgeBrakeStrength = 0.60 };

        filter.FilterMove(new PointI(100, 300), true, false, 96, 1000, settings);

        // 12 px in 10 ms = 1200 dp/s >= 900 dp/s -> 100% pass-through!
        var fast = filter.FilterMove(new PointI(112, 300), true, false, 96, 1010, settings);
        Assert.False(fast.Applied);
        Assert.Equal(new PointI(112, 300), fast.AdjustedCursor);

        // Exact threshold 9 px in 10 ms = 900 dp/s -> bypass!
        var exact = filter.FilterMove(new PointI(121, 300), true, false, 96, 1020, settings);
        Assert.False(exact.Applied);
        Assert.Equal(new PointI(121, 300), exact.AdjustedCursor);
    }

    [TestFact]
    public static void HighDpi_VelocityThresholdScalesByDpi()
    {
        var filter = new EdgeBrakeFilter();
        var settings = new AppSettings { EdgeBrakeEnabled = true, EdgeBrakeStrength = 0.50 };

        filter.FilterMove(new PointI(100, 300), true, false, 192, 1000, settings);

        // At 192 DPI (200%), 14 px in 10 ms = 7 dp / 10 ms = 700 dp/s < 900 dp/s -> BRAKED!
        var slowAt200 = filter.FilterMove(new PointI(114, 300), true, false, 192, 1010, settings);
        Assert.True(slowAt200.Applied);
        Assert.Equal(new PointI(107, 300), slowAt200.AdjustedCursor);

        // 20 px in 10 ms at 192 DPI = 1000 dp/s >= 900 dp/s -> BYPASSED!
        var fastAt200 = filter.FilterMove(new PointI(127, 300), true, false, 192, 1020, settings);
        Assert.False(fastAt200.Applied);
        Assert.Equal(new PointI(127, 300), fastAt200.AdjustedCursor);
    }

    [TestFact]
    public static void DisabledDraggingOutsideAndReset_BypassAndClearResiduals()
    {
        var filter = new EdgeBrakeFilter();
        var settings = new AppSettings { EdgeBrakeEnabled = true, EdgeBrakeStrength = 0.45 };

        // Accumulate partial residual (+1px -> 0.55 residual)
        filter.FilterMove(new PointI(100, 300), true, false, 96, 1000, settings);
        var held = filter.FilterMove(new PointI(101, 300), true, false, 96, 1010, settings);
        Assert.True(held.Applied);
        Assert.Equal(new PointI(100, 300), held.AdjustedCursor);

        // Outside Enter Zone -> bypass and clear residuals
        var outside = filter.FilterMove(new PointI(102, 300), isInEnterZone: false, isDragging: false, 96, 1020, settings);
        Assert.False(outside.Applied);
        Assert.Equal(new PointI(102, 300), outside.AdjustedCursor);

        // Dragging -> bypass
        var dragging = filter.FilterMove(new PointI(104, 300), isInEnterZone: true, isDragging: true, 96, 1030, settings);
        Assert.False(dragging.Applied);
        Assert.Equal(new PointI(104, 300), dragging.AdjustedCursor);

        // Disabled -> bypass
        var disabled = new AppSettings { EdgeBrakeEnabled = false, EdgeBrakeStrength = 0.45 };
        var off = filter.FilterMove(new PointI(106, 300), true, false, 96, 1040, disabled);
        Assert.False(off.Applied);

        // Reset -> next move establishes fresh anchor without residual carryover
        filter.Reset();
        var fresh = filter.FilterMove(new PointI(500, 500), true, false, 96, 2000, settings);
        Assert.False(fresh.Applied);
        Assert.Equal(new PointI(500, 500), fresh.AdjustedCursor);

        // After fresh anchor, a +1px move must hold at 500 (proving old 0.55 residual was cleared!)
        var freshStep = filter.FilterMove(new PointI(501, 500), true, false, 96, 2010, settings);
        Assert.True(freshStep.Applied);
        Assert.Equal(new PointI(500, 500), freshStep.AdjustedCursor);
    }

    [TestFact]
    public static void LongTimeGap_ResetsAnchorAndDoesNotPullBackWarp()
    {
        var filter = new EdgeBrakeFilter();
        var settings = new AppSettings { EdgeBrakeEnabled = true, EdgeBrakeStrength = 0.45 };

        filter.FilterMove(new PointI(100, 300), true, false, 96, 1000, settings);
        // 2-second idle pause followed by a 200px jump -> must NOT brake!
        var warped = filter.FilterMove(new PointI(300, 300), true, false, 96, 3000, settings);
        Assert.False(warped.Applied);
        Assert.Equal(new PointI(300, 300), warped.AdjustedCursor);
    }
}
