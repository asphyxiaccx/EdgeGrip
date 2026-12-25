using EdgeGrip.Core;

namespace EdgeGrip.Core.Tests;

public static class HitZoneGeometryTests
{
    private static WindowSnapshot MakeWin(
        nint hwnd,
        RectI rect,
        int dpi = 96,
        bool eligible = true,
        bool foreground = false,
        string proc = "app.exe") =>
        new(hwnd, rect, rect, dpi, eligible, foreground, false, proc);

    [TestFact]
    public static void ScaleDp_MixedDpisAndFallbacks()
    {
        Assert.Equal(0, HitZoneGeometry.ScaleDp(0, 96));
        Assert.Equal(12, HitZoneGeometry.ScaleDp(12, 96));
        Assert.Equal(15, HitZoneGeometry.ScaleDp(12, 120));
        Assert.Equal(18, HitZoneGeometry.ScaleDp(12, 144));
        Assert.Equal(24, HitZoneGeometry.ScaleDp(12, 192));
        Assert.Equal(4, HitZoneGeometry.ScaleDp(2, 192));
        Assert.Equal(3, HitZoneGeometry.ScaleDp(2, 144));
        Assert.Equal(12, HitZoneGeometry.ScaleDp(12, 0));    // fallback to 96
        Assert.Equal(12, HitZoneGeometry.ScaleDp(12, -96));  // fallback to 96
    }

    [TestFact]
    public static void RightEdge_ProtectsScrollbar_InEnterAndExitZones()
    {
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 24, CornerLengthDp = 24 };
        var win = new RectI(100, 100, 1100, 800);

        RectI enter = HitZoneGeometry.ComputeEnterRect(win, ResizeEdge.Right, settings, 96);
        Assert.Equal(1098, enter.Left);  // 2 dp inward ONLY
        Assert.Equal(1112, enter.Right); // 12 dp outward

        RectI exit = HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Right, settings, 96);
        Assert.Equal(1097, exit.Left);   // HARD CLAMP <= 3 dp inward even when ExitCushionDp = 24!
        Assert.Equal(1136, exit.Right);  // 12 + 24 = 36 dp outward

        // Scrollbar lies ~4..17 px inside right edge: MUST never be inside Enter or Exit!
        for (int inset = 4; inset <= 18; inset++)
        {
            var pt = new PointI(win.Right - inset, 450);
            Assert.False(enter.Contains(pt), $"Enter should not cover right scrollbar at inset={inset}");
            Assert.False(exit.Contains(pt), $"Exit should not cover right scrollbar at inset={inset}");
        }
    }

    [TestFact]
    public static void TopRightCorner_ProtectsCloseXButton_InEnterAndExitZones()
    {
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 24, CornerLengthDp = 24 };
        var win = new RectI(100, 100, 1100, 800);

        // Outward is 12+6 = 18 dp in Enter, 18+24 = 42 dp in Exit.
        var (enterH, enterV) = HitZoneGeometry.ComputeCornerEnterArms(win, ResizeEdge.TopRight, settings, 96);
        Assert.Equal(100 - 18, enterH.Top);
        Assert.Equal(100 + 2, enterH.Bottom); // 2 dp inward from top
        Assert.Equal(1100 - 24, enterH.Left);
        Assert.Equal(1100 + 18, enterH.Right);
        Assert.Equal(1100 - 2, enterV.Left);  // 2 dp inward from right
        Assert.Equal(1100 + 18, enterV.Right);
        Assert.Equal(100 - 18, enterV.Top);
        Assert.Equal(100 + 24, enterV.Bottom);

        var (exitH, exitV) = HitZoneGeometry.ComputeCornerExitArms(win, ResizeEdge.TopRight, settings, 96);
        Assert.Equal(100 + 3, exitH.Bottom);  // HARD CLAMP <= 3 dp inward even when ExitCushionDp=24!
        Assert.Equal(1100 - 3, exitV.Left);   // HARD CLAMP <= 3 dp inward!
        Assert.Equal(1100 + 42, exitV.Right); // 18 + 24 outward
        Assert.Equal(100 - 42, exitH.Top);    // 18 + 24 outward

        // Close X button covers roughly [R-46..R-4, T+4..T+32]: MUST NEVER hit TopRight or any edge!
        var snapshots = new[] { MakeWin(1, win, 96, eligible: true, foreground: true) };
        for (int dx = 4; dx <= 44; dx += 4)
        {
            for (int dy = 4; dy <= 30; dy += 4)
            {
                var closePt = new PointI(win.Right - dx, win.Top + dy);
                Assert.False(HitZoneGeometry.IsPointInEnterZone(win, ResizeEdge.TopRight, closePt, settings, 96),
                    $"TopRight Enter must not cover Close X at {closePt}");
                Assert.False(HitZoneGeometry.IsPointInExitZone(win, ResizeEdge.TopRight, closePt, settings, 96),
                    $"TopRight Exit must not cover Close X at {closePt}");
                var hit = HitZoneGeometry.HitTestSnapshots(snapshots, closePt, settings);
                Assert.Equal(ResizeEdge.None, hit.Edge, $"HitTest must not steal Close X at {closePt}");
            }
        }

        // Approaching TopRight from OUTSIDE is super generous (18 dp outward, 24 dp along edge)!
        Assert.Equal(ResizeEdge.TopRight, HitZoneGeometry.HitTestSnapshots(snapshots, new PointI(1117, 83), settings).Edge);
        Assert.Equal(ResizeEdge.TopRight, HitZoneGeometry.HitTestSnapshots(snapshots, new PointI(1080, 90), settings).Edge);
        Assert.Equal(ResizeEdge.TopRight, HitZoneGeometry.HitTestSnapshots(snapshots, new PointI(1110, 120), settings).Edge);
    }

    [TestFact]
    public static void OtherEdgesAndCorners_AsymmetricExitInwardClamp()
    {
        var win = new RectI(200, 200, 1200, 900);

        // ExitCushionDp = 12 -> inward clamped to 8 dp; ExitCushionDp = 24 -> still clamped to 8 dp.
        foreach (int cushionDp in new[] { 12, 24 })
        {
            var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = cushionDp, CornerLengthDp = 24 };

            RectI leftExit = HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Left, settings, 96);
            Assert.Equal(win.Left - 12 - cushionDp, leftExit.Left);
            Assert.Equal(win.Left + 8, leftExit.Right);

            RectI topExit = HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Top, settings, 96);
            Assert.Equal(win.Top - 12 - cushionDp, topExit.Top);
            Assert.Equal(win.Top + 8, topExit.Bottom);

            RectI bottomExit = HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Bottom, settings, 96);
            Assert.Equal(win.Bottom - 8, bottomExit.Top);
            Assert.Equal(win.Bottom + 12 + cushionDp, bottomExit.Bottom);

            var (tlH, tlV) = HitZoneGeometry.ComputeCornerExitArms(win, ResizeEdge.TopLeft, settings, 96);
            Assert.Equal(win.Left - 16 - cushionDp, tlH.Left);
            Assert.Equal(win.Top + 8, tlH.Bottom);
            Assert.Equal(win.Left + 8, tlV.Right);
        }

        // ExitCushionDp = 0 -> Exit equals Enter (never shrinks smaller than Enter!)
        var zeroCushion = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 0, CornerLengthDp = 24 };
        Assert.Equal(
            HitZoneGeometry.ComputeEnterRect(win, ResizeEdge.Left, zeroCushion, 96),
            HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Left, zeroCushion, 96));
        Assert.Equal(
            HitZoneGeometry.ComputeEnterRect(win, ResizeEdge.Right, zeroCushion, 96),
            HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Right, zeroCushion, 96));

        // ExitCushionDp = 5 -> Left inward is 5 dp (<= min(5, 8)), TopLeft stays >= enterInward (6 dp).
        var midCushion = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 5, CornerLengthDp = 24 };
        Assert.Equal(win.Left + 5, HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Left, midCushion, 96).Right);
        Assert.Equal(win.Left + 6, HitZoneGeometry.ComputeCornerExitArms(win, ResizeEdge.TopLeft, midCushion, 96).VerticalArm.Right);
    }

    [TestFact]
    public static void MixedDpi_ScalesEnterAndExitZonesProportionally()
    {
        var settings = new AppSettings();
        var win = new RectI(500, 500, 1500, 1200);

        // At 192 DPI (200%): 12dp -> 24px outward, 2dp -> 4px right inward, 3dp -> 6px right exit inward.
        RectI rightEnter200 = HitZoneGeometry.ComputeEnterRect(win, ResizeEdge.Right, settings, 192);
        Assert.Equal(1500 - 4, rightEnter200.Left);
        Assert.Equal(1500 + 24, rightEnter200.Right);

        RectI rightExit200 = HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Right, settings, 192);
        Assert.Equal(1500 - 6, rightExit200.Left);
        Assert.Equal(1500 + 48, rightExit200.Right);

        // At 144 DPI (150%): 12dp -> 18px outward, 8dp -> 12px left exit inward.
        RectI leftExit150 = HitZoneGeometry.ComputeExitRect(win, ResizeEdge.Left, settings, 144);
        Assert.Equal(500 - 36, leftExit150.Left);
        Assert.Equal(500 + 12, leftExit150.Right);
    }

    [TestFact]
    public static void ZOrder_OccludedLowerWindowNeverBleedsThroughHigherWindow()
    {
        var settings = new AppSettings();
        var topWin = MakeWin(1, new RectI(100, 100, 700, 600), foreground: true);
        var lowerWin = MakeWin(2, new RectI(350, 50, 950, 700), foreground: false);
        var snapshots = new[] { topWin, lowerWin };

        // Lower window's Left edge runs vertically at x = 350 directly underneath topWin's interior!
        var hit = HitZoneGeometry.HitTestSnapshots(snapshots, new PointI(350, 350), settings);
        Assert.False(hit.IsInEnterZone);
        Assert.Null(hit.Window);

        // Even an INELIGIBLE higher window (e.g. blacklisted/elevated dialog) blocks lower eligible window!
        var ineligibleTop = MakeWin(10, new RectI(100, 100, 700, 600), eligible: false, foreground: true);
        var blocked = HitZoneGeometry.HitTestSnapshots(new[] { ineligibleTop, lowerWin }, new PointI(350, 350), settings);
        Assert.False(blocked.IsInEnterZone);
        Assert.Null(blocked.Window);

        // Unoccluded lower window's own Right edge (x = 950, outside topWin) DOES work!
        var visibleEdge = HitZoneGeometry.HitTestSnapshots(snapshots, new PointI(955, 350), settings);
        Assert.True(visibleEdge.IsInEnterZone);
        Assert.Equal((nint)2, visibleEdge.Window!.Hwnd);
        Assert.Equal(ResizeEdge.Right, visibleEdge.Edge);
    }

    [TestFact]
    public static void ZOrder_ForegroundWinsSharedTiledBorder()
    {
        var settings = new AppSettings();
        var leftRect = new RectI(0, 0, 960, 1040);
        var rightRect = new RectI(960, 0, 1920, 1040);

        // Case 1: Left is foreground -> left's outward right halo wins at x = 965.
        var fgLeft = new[]
        {
            MakeWin(1, leftRect, foreground: true),
            MakeWin(2, rightRect, foreground: false)
        };
        var hit1 = HitZoneGeometry.HitTestSnapshots(fgLeft, new PointI(965, 500), settings);
        Assert.Equal((nint)1, hit1.Window!.Hwnd);
        Assert.Equal(ResizeEdge.Right, hit1.Edge);

        // Case 2: Right is foreground -> right's outward left halo wins at x = 955.
        var fgRight = new[]
        {
            MakeWin(2, rightRect, foreground: true),
            MakeWin(1, leftRect, foreground: false)
        };
        var hit2 = HitZoneGeometry.HitTestSnapshots(fgRight, new PointI(955, 500), settings);
        Assert.Equal((nint)2, hit2.Window!.Hwnd);
        Assert.Equal(ResizeEdge.Left, hit2.Edge);

        // Case 3: Topmost non-foreground window tiled next to Foreground window must NOT steal foreground's body.
        var topmostTiled = new[]
        {
            MakeWin(99, leftRect, foreground: false),
            MakeWin(2, rightRect, foreground: true)
        };
        var fgBodyHit = HitZoneGeometry.HitTestSnapshots(topmostTiled, new PointI(968, 500), settings);
        Assert.False(fgBodyHit.IsInEnterZone);
        Assert.Null(fgBodyHit.Window);
    }

    [TestFact]
    public static void ZOrder_UnoccludedBackgroundWindowWorksOverDesktopAndMaximizedBackdrop()
    {
        var settings = new AppSettings();
        var fgElsewhere = MakeWin(1, new RectI(0, 0, 600, 600), foreground: true);
        var bgNotepad = MakeWin(2, new RectI(800, 200, 1400, 700), foreground: false);
        var bgMaxChrome = MakeWin(3, new RectI(0, 0, 1920, 1040), eligible: false, foreground: false);

        var snapshots = new[] { fgElsewhere, bgNotepad, bgMaxChrome };

        // Outward halo of unoccluded bgNotepad over maximized Chrome backdrop works!
        var hit = HitZoneGeometry.HitTestSnapshots(snapshots, new PointI(792, 450), settings);
        Assert.True(hit.IsInEnterZone);
        Assert.Equal((nint)2, hit.Window!.Hwnd);
        Assert.Equal(ResizeEdge.Left, hit.Edge);
    }

    [TestFact]
    public static void FindEligibleWindowAtPoint_And_IsEdgeOccluded()
    {
        var topIneligible = MakeWin(1, new RectI(0, 0, 400, 400), eligible: false, foreground: true);
        var lowerEligible = MakeWin(2, new RectI(100, 100, 800, 600), eligible: true, foreground: false);
        var snapshots = new[] { topIneligible, lowerEligible };

        // Topmost window at (200, 200) is ineligible -> must return null, never penetrate!
        Assert.Null(HitZoneGeometry.FindEligibleWindowAtPoint(snapshots, new PointI(200, 200)));

        // Unoccluded region of lowerEligible at (600, 400) -> returns lowerEligible!
        var found = HitZoneGeometry.FindEligibleWindowAtPoint(snapshots, new PointI(600, 400));
        Assert.NotNull(found);
        Assert.Equal((nint)2, found!.Hwnd);

        // Empty desktop -> null.
        Assert.Null(HitZoneGeometry.FindEligibleWindowAtPoint(snapshots, new PointI(1500, 900)));

        // Occlusion checks for lowerEligible:
        // Left edge at y=250 is under topIneligible [0..400, 0..400] -> occluded!
        Assert.True(HitZoneGeometry.IsEdgeOccluded(snapshots, 2, ResizeEdge.Left, new PointI(100, 250)));
        // TopLeft corner (100, 100) is under topIneligible -> occluded!
        Assert.True(HitZoneGeometry.IsEdgeOccluded(snapshots, 2, ResizeEdge.TopLeft, new PointI(100, 100)));
        // Right edge at y=300 (x=799) is NOT covered -> not occluded!
        Assert.False(HitZoneGeometry.IsEdgeOccluded(snapshots, 2, ResizeEdge.Right, new PointI(799, 300)));
        // Left edge at y=550 (below topIneligible's y=400) -> not occluded!
        Assert.False(HitZoneGeometry.IsEdgeOccluded(snapshots, 2, ResizeEdge.Left, new PointI(100, 550)));
        // Unknown HWND -> treated as occluded.
        Assert.True(HitZoneGeometry.IsEdgeOccluded(snapshots, 999, ResizeEdge.Right, new PointI(500, 300)));
    }

    [TestFact]
    public static void ZOrder_TopmostWindowCoveringForeground_OccludesForeground()
    {
        var settings = new AppSettings();
        var topmostPiP = MakeWin(1, new RectI(200, 100, 700, 500), eligible: true, foreground: false);
        var foregroundBehind = MakeWin(2, new RectI(400, 50, 1200, 800), eligible: true, foreground: true);
        var snaps = new[] { topmostPiP, foregroundBehind };

        // Foreground's Left edge at x=400 is physically covered by topmostPiP's interior -> MUST NOT bleed!
        var hit = HitZoneGeometry.HitTestSnapshots(snaps, new PointI(400, 300), settings);
        Assert.False(hit.IsInEnterZone);
        Assert.Null(hit.Window);

        // Foreground's Right edge at x=1200 is unoccluded -> works!
        var rightHit = HitZoneGeometry.HitTestSnapshots(snaps, new PointI(1205, 300), settings);
        Assert.True(rightHit.IsInEnterZone);
        Assert.Equal((nint)2, rightHit.Window!.Hwnd);
        Assert.Equal(ResizeEdge.Right, rightHit.Edge);
    }

    [TestFact]
    public static void TinyWindow_ClampsCornerLengthsWithoutInvertingRects()
    {
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12, CornerLengthDp = 40 };
        var tiny = new RectI(100, 100, 130, 120); // 30x20 < 2*40

        foreach (ResizeEdge edge in Enum.GetValues<ResizeEdge>())
        {
            if (edge == ResizeEdge.None) continue;
            RectI enter = HitZoneGeometry.ComputeEnterRect(tiny, edge, settings, 96);
            RectI exit = HitZoneGeometry.ComputeExitRect(tiny, edge, settings, 96);
            Assert.True(enter.Right >= enter.Left && enter.Bottom >= enter.Top, $"Inverted enter rect for {edge}");
            Assert.True(exit.Right >= exit.Left && exit.Bottom >= exit.Top, $"Inverted exit rect for {edge}");
        }

        // Corners still win on tiny window without throwing
        var snaps = new[] { MakeWin(1, tiny, foreground: true) };
        var hit = HitZoneGeometry.HitTestSnapshots(snaps, new PointI(95, 95), settings);
        Assert.Equal(ResizeEdge.TopLeft, hit.Edge);
    }

    [TestFact]
    public static void TaskbarOccluder_WindowExtendingBehindTaskbar_BuriedEdgeAndPeekingCornerNeverEngage()
    {
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12, CornerLengthDp = 24 };
        var taskbar = MakeWin(100, new RectI(0, 1032, 1920, 1080), eligible: false, foreground: false, proc: "explorer.exe");
        // Window bottom at 1050 extends 18px behind taskbar [1032..1080); BottomRight corner arm reaches up to 1050-24=1026 (6px above taskbar!).
        var wechat = MakeWin(200, new RectI(400, 100, 1200, 1050), eligible: true, foreground: true, proc: "wechat.exe");
        var snaps = new[] { taskbar, wechat };

        // IsPointOccludedForWindow checks higher-Z containment
        Assert.True(HitZoneGeometry.IsPointOccludedForWindow(snaps, 200, new PointI(800, 1040)));
        Assert.False(HitZoneGeometry.IsPointOccludedForWindow(snaps, 200, new PointI(800, 1030)));

        // Cursor directly on taskbar -> None
        Assert.Equal(ResizeEdge.None, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(800, 1040), settings).Edge);
        Assert.Equal(ResizeEdge.None, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(1205, 1040), settings).Edge);

        // Cursor 1px ABOVE taskbar on buried BottomRight corner arm (y=1031 is in [1026..1066)) -> probe (1199, 1049) is in taskbar!
        Assert.True(HitZoneGeometry.IsEdgeOccluded(snaps, 200, ResizeEdge.BottomRight, new PointI(1205, 1031)));
        var peekingHit = HitZoneGeometry.HitTestSnapshots(snaps, new PointI(1205, 1031), settings);
        Assert.False(peekingHit.IsInEnterZone);
        Assert.Equal(ResizeEdge.None, peekingHit.Edge);

        // Same for BottomLeft corner arm peeking 1px above taskbar
        Assert.True(HitZoneGeometry.IsEdgeOccluded(snaps, 200, ResizeEdge.BottomLeft, new PointI(395, 1031)));
        Assert.Equal(ResizeEdge.None, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(395, 1031), settings).Edge);

        // Fully buried Bottom exit rect clips to empty!
        RectI rawBottomExit = HitZoneGeometry.ComputeExitRect(wechat.VisibleRect, ResizeEdge.Bottom, settings, 96);
        Assert.True(HitZoneGeometry.ClipRectAgainstHigherOccluders(rawBottomExit, snaps, 200, ResizeEdge.Bottom).IsEmpty);

        // Unoccluded Right edge well above taskbar still works, and its exit rect clips strictly <= taskbar.Top!
        var highRight = HitZoneGeometry.HitTestSnapshots(snaps, new PointI(1205, 500), settings);
        Assert.True(highRight.IsInEnterZone);
        Assert.Equal(ResizeEdge.Right, highRight.Edge);
        RectI rawRightExit = HitZoneGeometry.ComputeExitRect(wechat.VisibleRect, ResizeEdge.Right, settings, 96);
        RectI clippedRightExit = HitZoneGeometry.ClipRectAgainstHigherOccluders(rawRightExit, snaps, 200, ResizeEdge.Right);
        Assert.False(clippedRightExit.Intersects(taskbar.VisibleRect));
        Assert.True(clippedRightExit.Bottom <= taskbar.VisibleRect.Top);
    }

    [TestFact]
    public static void TaskbarAndSidebars_FlushWindow_ClipsExitRectStrictlyWithZeroOverlap()
    {
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12, CornerLengthDp = 24 };
        var taskbar = MakeWin(1, new RectI(0, 1032, 1920, 1080), eligible: false, proc: "explorer.exe");
        var leftBar = MakeWin(2, new RectI(0, 0, 300, 1032), eligible: false, proc: "sidebar.exe");
        var rightBar = MakeWin(3, new RectI(1600, 0, 1920, 1032), eligible: false, proc: "sidebar.exe");
        var topBar = MakeWin(4, new RectI(300, 0, 1600, 48), eligible: false, proc: "topbar.exe");

        // Window flush against all 4 occluders!
        var win = MakeWin(10, new RectI(300, 48, 1600, 1032), eligible: true, foreground: true);
        var snaps = new[] { taskbar, leftBar, rightBar, topBar, win };

        // Bottom flush with taskbar: cursor on taskbar returns None; 2dp above returns Bottom with clipped exit <= 1032
        Assert.Equal(ResizeEdge.None, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(800, 1032), settings).Edge);
        var bottomHit = HitZoneGeometry.HitTestSnapshots(snaps, new PointI(800, 1030), settings);
        Assert.Equal(ResizeEdge.Bottom, bottomHit.Edge);
        RectI bottomExit = HitZoneGeometry.ClipRectAgainstHigherOccluders(
            HitZoneGeometry.ComputeExitRect(win.VisibleRect, ResizeEdge.Bottom, settings, 96), snaps, 10, ResizeEdge.Bottom);
        Assert.Equal(1032, bottomExit.Bottom);
        Assert.False(bottomExit.Intersects(taskbar.VisibleRect));

        // Left flush with leftBar: cursor on leftBar returns None; 2dp inside hits Left with clipped exit.Left >= 300
        Assert.Equal(ResizeEdge.None, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(298, 500), settings).Edge);
        Assert.Equal(ResizeEdge.Left, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(302, 500), settings).Edge);
        RectI leftExit = HitZoneGeometry.ClipRectAgainstHigherOccluders(
            HitZoneGeometry.ComputeExitRect(win.VisibleRect, ResizeEdge.Left, settings, 96), snaps, 10, ResizeEdge.Left);
        Assert.Equal(300, leftExit.Left);
        Assert.False(leftExit.Intersects(leftBar.VisibleRect));

        // Right flush with rightBar: cursor on rightBar returns None; 1dp inside hits Right with clipped exit.Right <= 1600
        Assert.Equal(ResizeEdge.None, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(1600, 500), settings).Edge);
        Assert.Equal(ResizeEdge.Right, HitZoneGeometry.HitTestSnapshots(snaps, new PointI(1599, 500), settings).Edge);
        RectI rightExit = HitZoneGeometry.ClipRectAgainstHigherOccluders(
            HitZoneGeometry.ComputeExitRect(win.VisibleRect, ResizeEdge.Right, settings, 96), snaps, 10, ResizeEdge.Right);
        Assert.Equal(1600, rightExit.Right);
        Assert.False(rightExit.Intersects(rightBar.VisibleRect));

        // Top flush with topBar: clipped exit.Top >= 48
        RectI topExit = HitZoneGeometry.ClipRectAgainstHigherOccluders(
            HitZoneGeometry.ComputeExitRect(win.VisibleRect, ResizeEdge.Top, settings, 96), snaps, 10, ResizeEdge.Top);
        Assert.Equal(48, topExit.Top);
        Assert.False(topExit.Intersects(topBar.VisibleRect));

        // BottomRight corner flush against BOTH taskbar AND rightBar: clips BOTH axes cleanly!
        RectI brExit = HitZoneGeometry.ClipRectAgainstHigherOccluders(
            HitZoneGeometry.ComputeExitRect(win.VisibleRect, ResizeEdge.BottomRight, settings, 96), snaps, 10, ResizeEdge.BottomRight);
        Assert.Equal(1032, brExit.Bottom);
        Assert.Equal(1600, brExit.Right);
        Assert.False(brExit.Intersects(taskbar.VisibleRect));
        Assert.False(brExit.Intersects(rightBar.VisibleRect));
    }
}
