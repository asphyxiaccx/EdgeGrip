using EdgeGrip.Core;

namespace EdgeGrip.Core.Tests;

public static class HysteresisControllerTests
{
    private static WindowSnapshot MakeWin(
        nint hwnd,
        RectI rect,
        int dpi = 96,
        bool eligible = true,
        bool foreground = true) =>
        new(hwnd, rect, rect, dpi, eligible, foreground, false, "app.exe");

    [TestFact]
    public static void IdleToEngaged_And_SmoothEdgeToCornerSwitch()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings();
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        // Start outside all zones
        var u0 = ctrl.UpdatePointer(snaps, new PointI(50, 400), 1000, settings);
        Assert.Equal(HysteresisState.Idle, u0.State);
        Assert.False(u0.StateChanged);

        // Enter Left edge Enter Zone (x = 95)
        var u1 = ctrl.UpdatePointer(snaps, new PointI(95, 400), 1016, settings);
        Assert.Equal(HysteresisState.Engaged, u1.State);
        Assert.Equal(ResizeEdge.Left, u1.Edge);
        Assert.True(u1.StateChanged);
        Assert.True(ctrl.CanStartBorderDrag(new PointI(95, 400), 1016));

        // Slide up along Left edge into TopLeft corner Enter Zone -> seamless switch without dropping to Idle!
        var u2 = ctrl.UpdatePointer(snaps, new PointI(95, 110), 1032, settings);
        Assert.Equal(HysteresisState.Engaged, u2.State);
        Assert.Equal(ResizeEdge.TopLeft, u2.Edge);
        Assert.True(u2.StateChanged);
        Assert.Equal((nint)1, ctrl.ActiveHwnd);
    }

    [TestFact]
    public static void SlowOutwardMicroDrift_Enters120msGrace_AndRecoversOrExpires()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12 };
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        // Engage Left edge (Enter x in [88..103), Exit x in [76..108))
        ctrl.UpdatePointer(snaps, new PointI(92, 400), 1000, settings);
        Assert.Equal(HysteresisState.Engaged, ctrl.State);

        // Move slowly outward into Exit Cushion (x = 78)
        var inCushion = ctrl.UpdatePointer(snaps, new PointI(78, 400), 1100, settings);
        Assert.Equal(HysteresisState.Engaged, inCushion.State);

        // Slow outward drift past Exit Cushion (x = 74, 4 dp in 50 ms = 80 dp/s <= 450 dp/s) -> Grace!
        var grace = ctrl.UpdatePointer(snaps, new PointI(74, 400), 1150, settings);
        Assert.Equal(HysteresisState.Grace, grace.State);
        Assert.True(grace.StateChanged);

        // During Grace, outside window & <= 120ms: CanStartBorderDrag is TRUE!
        Assert.True(ctrl.CanStartBorderDrag(new PointI(74, 400), 1200));
        Assert.True(ctrl.CanStartBorderDrag(new PointI(74, 400), 1270));  // exact +120ms
        Assert.False(ctrl.CanStartBorderDrag(new PointI(74, 400), 1271)); // +121ms expired!
        Assert.False(ctrl.CanStartBorderDrag(new PointI(105, 400), 1200)); // inside window -> NEVER!

        // Drift back into Exit Cushion within 120ms (t = 1230, +80ms) -> seamless recovery to Engaged!
        var recovered = ctrl.UpdatePointer(snaps, new PointI(78, 400), 1230, settings);
        Assert.Equal(HysteresisState.Engaged, recovered.State);
        Assert.True(recovered.StateChanged);

        // Now trigger Grace again and let it expire past 120ms -> Idle!
        ctrl.UpdatePointer(snaps, new PointI(74, 400), 1280, settings);
        Assert.Equal(HysteresisState.Grace, ctrl.State);
        var expired = ctrl.UpdatePointer(snaps, new PointI(73, 400), 1405, settings);
        Assert.Equal(HysteresisState.Idle, expired.State);
        Assert.True(expired.StateChanged);
    }

    [TestFact]
    public static void InwardExit_AlwaysImmediateIdle_ZeroGrace_ProtectsScrollbarAndCloseX()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12 };
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        // Case 1: Right edge -> creep slowly inward to scrollbar (x = 1096, 4px inside, only 40 dp/s) -> IMMEDIATE Idle!
        ctrl.UpdatePointer(snaps, new PointI(1099, 450), 1000, settings);
        Assert.Equal(HysteresisState.Engaged, ctrl.State);
        Assert.Equal(ResizeEdge.Right, ctrl.ActiveEdge);

        var inwardRight = ctrl.UpdatePointer(snaps, new PointI(1096, 450), 1075, settings);
        Assert.Equal(HysteresisState.Idle, inwardRight.State);
        Assert.False(ctrl.CanStartBorderDrag(new PointI(1096, 450), 1075));

        // Case 2: TopRight corner -> move slowly into Close X button (1094, 106) -> IMMEDIATE Idle!
        ctrl.UpdatePointer(snaps, new PointI(1102, 98), 2000, settings);
        Assert.Equal(HysteresisState.Engaged, ctrl.State);
        Assert.Equal(ResizeEdge.TopRight, ctrl.ActiveEdge);

        var closeX = ctrl.UpdatePointer(snaps, new PointI(1094, 106), 2100, settings);
        Assert.Equal(HysteresisState.Idle, closeX.State);

        // Case 3: Even while in outward Grace, moving inside the window cancels Grace IMMEDIATELY!
        ctrl.UpdatePointer(snaps, new PointI(90, 400), 3000, settings);  // Engaged Left
        ctrl.UpdatePointer(snaps, new PointI(77, 400), 3100, settings);  // Cushion
        ctrl.UpdatePointer(snaps, new PointI(74, 400), 3150, settings);  // Grace
        Assert.Equal(HysteresisState.Grace, ctrl.State);

        var jumpedInside = ctrl.UpdatePointer(snaps, new PointI(120, 400), 3170, settings);
        Assert.Equal(HysteresisState.Idle, jumpedInside.State);
    }

    [TestFact]
    public static void FastOutwardExit_Above450DpPerSec_ZeroGrace()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12 };
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        // Engage Left edge (Enter [88..103), Exit [76..108))
        ctrl.UpdatePointer(snaps, new PointI(92, 400), 1000, settings);
        ctrl.UpdatePointer(snaps, new PointI(80, 400), 1100, settings); // still in cushion
        Assert.Equal(HysteresisState.Engaged, ctrl.State);

        // Move 10 dp outward in 15 ms (~667 dp/s > 450 dp/s) -> Immediate Idle, NO Grace!
        var fastOut = ctrl.UpdatePointer(snaps, new PointI(70, 400), 1115, settings);
        Assert.Equal(HysteresisState.Idle, fastOut.State);
    }

    [TestFact]
    public static void FastEscape_TwoConsecutiveFramesAbove900DpPerSecMovingAway_ExitsInsideCushion()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 24 };
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        // Left Enter [88..103), Exit [64..108) -> 24 dp wide outward cushion!
        ctrl.UpdatePointer(snaps, new PointI(90, 400), 1000, settings);
        Assert.Equal(HysteresisState.Engaged, ctrl.State);

        // Frame 1: move from 90 -> 80 in 8 ms (1250 dp/s > 900), still inside Exit Cushion -> streak = 1, still Engaged!
        var f1 = ctrl.UpdatePointer(snaps, new PointI(80, 400), 1008, settings);
        Assert.Equal(HysteresisState.Engaged, f1.State);

        // Frame 2: move from 80 -> 70 in 8 ms (1250 dp/s > 900), STILL inside Exit Cushion [64..108) -> streak = 2 -> IMMEDIATE IDLE!
        var f2 = ctrl.UpdatePointer(snaps, new PointI(70, 400), 1016, settings);
        Assert.Equal(HysteresisState.Idle, f2.State);
        Assert.True(f2.StateChanged);
    }

    [TestFact]
    public static void FastParallelMovementAlongEdge_DoesNotTriggerFastEscape()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 24 };
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        ctrl.UpdatePointer(snaps, new PointI(90, 300), 1000, settings);
        ctrl.UpdatePointer(snaps, new PointI(80, 300), 1100, settings); // inside cushion, slow

        // Fast parallel slide along Y (distance to Enter Zone remains constant at 8px!)
        var p1 = ctrl.UpdatePointer(snaps, new PointI(80, 320), 1110, settings); // 2000 dp/s parallel
        var p2 = ctrl.UpdatePointer(snaps, new PointI(80, 340), 1120, settings); // 2000 dp/s parallel
        Assert.Equal(HysteresisState.Engaged, p1.State);
        Assert.Equal(HysteresisState.Engaged, p2.State);
    }

    [TestFact]
    public static void FastEscape_RespectsHighDpiScaling()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 24 };
        // 192 DPI (200%): 12dp=24px, 24dp=48px; Left Enter [476..506), Exit [428..516).
        var win = MakeWin(1, new RectI(500, 500, 1500, 1200), dpi: 192);
        var snaps = new[] { win };

        ctrl.UpdatePointer(snaps, new PointI(480, 700), 1000, settings);
        Assert.Equal(HysteresisState.Engaged, ctrl.State);

        // Move 14 px in 10 ms at 192 DPI = 7 dp / 10 ms = 700 dp/s (< 900 dp/s, even though 1400 px/s!)
        var slowAt200 = ctrl.UpdatePointer(snaps, new PointI(466, 700), 1010, settings);
        var slowAt200_2 = ctrl.UpdatePointer(snaps, new PointI(452, 700), 1020, settings);
        Assert.Equal(HysteresisState.Engaged, slowAt200.State);
        Assert.Equal(HysteresisState.Engaged, slowAt200_2.State);
    }

    [TestFact]
    public static void CooldownAndDraggingLifecycle()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings();
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        // Engage -> Cooldown (e.g. wheel pass-through)
        ctrl.UpdatePointer(snaps, new PointI(95, 400), 1000, settings);
        ctrl.EnterCooldown(1000, 250);
        Assert.Equal(HysteresisState.Cooldown, ctrl.State);

        // Suppressed before expiry even inside Enter Zone
        var c1 = ctrl.UpdatePointer(snaps, new PointI(95, 400), 1100, settings);
        var c2 = ctrl.UpdatePointer(snaps, new PointI(95, 400), 1249, settings);
        Assert.Equal(HysteresisState.Cooldown, c1.State);
        Assert.Equal(HysteresisState.Cooldown, c2.State);
        Assert.False(ctrl.CanStartBorderDrag(new PointI(95, 400), 1200));

        // Re-engages cleanly at expiry (t = 1250)
        var afterCd = ctrl.UpdatePointer(snaps, new PointI(95, 400), 1250, settings);
        Assert.Equal(HysteresisState.Engaged, afterCd.State);

        // EnterDragging -> stays Dragging -> ExitDragging enters brief cooldown -> CancelToIdle
        ctrl.EnterDragging();
        Assert.Equal(HysteresisState.Dragging, ctrl.State);
        Assert.False(ctrl.CanStartBorderDrag(new PointI(95, 400), 1260));

        var duringDrag = ctrl.UpdatePointer(snaps, new PointI(50, 400), 1270, settings);
        Assert.Equal(HysteresisState.Dragging, duringDrag.State);

        ctrl.ExitDragging(1300);
        Assert.Equal(HysteresisState.Cooldown, ctrl.State);

        ctrl.CancelToIdle();
        Assert.Equal(HysteresisState.Idle, ctrl.State);
        Assert.Equal((nint)0, ctrl.ActiveHwnd);
    }

    [TestFact]
    public static void FastEscape_RequiresTwoConsecutiveFrames_SingleFastFrameDoesNotExit()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 24 };
        var win = MakeWin(1, new RectI(100, 100, 1100, 800));
        var snaps = new[] { win };

        ctrl.UpdatePointer(snaps, new PointI(90, 400), 1000, settings);
        // Frame 1: fast away (1250 dp/s) -> streak = 1
        var f1 = ctrl.UpdatePointer(snaps, new PointI(80, 400), 1008, settings);
        Assert.Equal(HysteresisState.Engaged, f1.State);

        // Frame 2: slow away (200 dp/s) -> streak resets to 0!
        var f2 = ctrl.UpdatePointer(snaps, new PointI(78, 400), 1018, settings);
        Assert.Equal(HysteresisState.Engaged, f2.State);

        // Frame 3: single fast away again (1250 dp/s) -> streak is only 1, still Engaged!
        var f3 = ctrl.UpdatePointer(snaps, new PointI(68, 400), 1026, settings);
        Assert.Equal(HysteresisState.Engaged, f3.State);
    }

    [TestFact]
    public static void EngagedBackgroundWindow_DropsLockWhenHigherWindowOccludesCursor()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings();
        var bg = MakeWin(2, new RectI(500, 100, 1100, 700), foreground: false);

        // Engage bg Left edge
        var u1 = ctrl.UpdatePointer(new[] { bg }, new PointI(495, 400), 1000, settings);
        Assert.Equal(HysteresisState.Engaged, u1.State);
        Assert.Equal((nint)2, ctrl.ActiveHwnd);

        // A higher-Z window appears covering cursor (495, 400) inside its interior
        var popup = MakeWin(1, new RectI(300, 200, 700, 600), eligible: false, foreground: true);
        var u2 = ctrl.UpdatePointer(new[] { popup, bg }, new PointI(495, 400), 1016, settings);
        Assert.Equal(HysteresisState.Idle, u2.State);
        Assert.True(u2.StateChanged);
    }

    [TestFact]
    public static void TaskbarFlush_ClipsActiveExitRect_AndSlowMoveOntoTaskbarExitsWithZeroGrace()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12, CornerLengthDp = 24 };
        var taskbar = MakeWin(100, new RectI(0, 1032, 1920, 1080), eligible: false, foreground: false);
        var win = MakeWin(200, new RectI(400, 100, 1200, 1032), eligible: true, foreground: true);
        var snaps = new[] { taskbar, win };

        // Hover 2dp above taskbar inside Bottom Enter Zone -> engages with clipped ActiveExitRect.Bottom <= 1032!
        var u1 = ctrl.UpdatePointer(snaps, new PointI(800, 1030), 1000, settings);
        Assert.Equal(HysteresisState.Engaged, u1.State);
        Assert.Equal(ResizeEdge.Bottom, u1.Edge);
        Assert.Equal(1032, u1.ActiveCushionRect.Bottom);
        Assert.Equal(1032, ctrl.ActiveExitRect.Bottom);
        Assert.False(ctrl.ActiveExitRect.Intersects(taskbar.VisibleRect));

        // Move very slowly (2px over 100ms = 20 dp/s << 450 dp/s) onto taskbar (y=1032) -> IMMEDIATE Idle (0 ms Grace)!
        var u2 = ctrl.UpdatePointer(snaps, new PointI(800, 1032), 1100, settings);
        Assert.Equal(HysteresisState.Idle, u2.State);
        Assert.True(u2.StateChanged);
        Assert.False(ctrl.CanStartBorderDrag(new PointI(800, 1032), 1100));
    }

    [TestFact]
    public static void TaskbarBuriedWindow_PeekingCornerNeverEngagesInHysteresis()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12, CornerLengthDp = 24 };
        var taskbar = MakeWin(100, new RectI(0, 1032, 1920, 1080), eligible: false, foreground: false);
        var win = MakeWin(200, new RectI(400, 100, 1200, 1050), eligible: true, foreground: true);
        var snaps = new[] { taskbar, win };

        // Cursor on taskbar or 1px above taskbar on buried BottomRight corner arm -> stays Idle!
        Assert.Equal(HysteresisState.Idle, ctrl.UpdatePointer(snaps, new PointI(800, 1040), 1000, settings).State);
        Assert.Equal(HysteresisState.Idle, ctrl.UpdatePointer(snaps, new PointI(1205, 1031), 1016, settings).State);
        Assert.False(ctrl.CanStartBorderDrag(new PointI(1205, 1031), 1016));
    }

    [TestFact]
    public static void TopmostLeftAndRightSidebars_ClipActiveExitRect_AndExitImmediatelyWithZeroGrace()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12, CornerLengthDp = 24 };
        var leftBar = MakeWin(1, new RectI(0, 0, 300, 1080), eligible: false, foreground: false);
        var rightBar = MakeWin(2, new RectI(1600, 0, 1920, 1080), eligible: false, foreground: false);
        var win = MakeWin(10, new RectI(300, 100, 1600, 800), eligible: true, foreground: true);
        var snaps = new[] { leftBar, rightBar, win };

        // Engage Left edge 2dp right of leftBar -> ActiveExitRect.Left >= 300
        var l1 = ctrl.UpdatePointer(snaps, new PointI(302, 450), 1000, settings);
        Assert.Equal(HysteresisState.Engaged, l1.State);
        Assert.Equal(ResizeEdge.Left, l1.Edge);
        Assert.Equal(300, ctrl.ActiveExitRect.Left);
        Assert.False(ctrl.ActiveExitRect.Intersects(leftBar.VisibleRect));

        // Drift slowly onto leftBar (x=299, 3px over 100ms = 30 dp/s) -> IMMEDIATE Idle (0 ms Grace)!
        var l2 = ctrl.UpdatePointer(snaps, new PointI(299, 450), 1100, settings);
        Assert.Equal(HysteresisState.Idle, l2.State);
        Assert.True(l2.StateChanged);

        // Engage Right edge 1dp left of rightBar -> ActiveExitRect.Right <= 1600
        var r1 = ctrl.UpdatePointer(snaps, new PointI(1599, 450), 2000, settings);
        Assert.Equal(HysteresisState.Engaged, r1.State);
        Assert.Equal(ResizeEdge.Right, r1.Edge);
        Assert.Equal(1600, ctrl.ActiveExitRect.Right);
        Assert.False(ctrl.ActiveExitRect.Intersects(rightBar.VisibleRect));

        // Drift slowly onto rightBar (x=1600, 1px over 100ms = 10 dp/s) -> IMMEDIATE Idle (0 ms Grace)!
        var r2 = ctrl.UpdatePointer(snaps, new PointI(1600, 450), 2100, settings);
        Assert.Equal(HysteresisState.Idle, r2.State);
        Assert.True(r2.StateChanged);

        // Also test buried window behind rightBar: peeking TopRight corner arm NEVER engages!
        var buriedWin = MakeWin(11, new RectI(900, 100, 1618, 800), eligible: true, foreground: true);
        var buriedSnaps = new[] { rightBar, buriedWin };
        Assert.Equal(HysteresisState.Idle, ctrl.UpdatePointer(buriedSnaps, new PointI(1599, 95), 3000, settings).State);
    }

    [TestFact]
    public static void GraceCancelledImmediately_WhenDriftingOntoTaskbar()
    {
        var ctrl = new HysteresisController();
        var settings = new AppSettings { OutwardHaloDp = 12, ExitCushionDp = 12, CornerLengthDp = 24 };
        // Window bottom at 1000, taskbar at 1032 (32px gap, so Exit Cushion extends to 1024, leaving an 8px gap [1024..1032)!)
        var taskbar = MakeWin(1, new RectI(0, 1032, 1920, 1080), eligible: false, foreground: false);
        var win = MakeWin(2, new RectI(400, 100, 1200, 1000), eligible: true, foreground: true);
        var snaps = new[] { taskbar, win };

        // Engage Bottom edge at y=1008 -> move to cushion y=1022 -> slow outward drift to y=1026 (in 8px gap) -> Grace!
        ctrl.UpdatePointer(snaps, new PointI(800, 1008), 1000, settings);
        ctrl.UpdatePointer(snaps, new PointI(800, 1022), 1100, settings);
        var grace = ctrl.UpdatePointer(snaps, new PointI(800, 1026), 1150, settings);
        Assert.Equal(HysteresisState.Grace, grace.State);

        // Within 120ms Grace (only +20ms later), move onto taskbar (y=1032) -> IMMEDIATE Idle!
        var ontoTaskbar = ctrl.UpdatePointer(snaps, new PointI(800, 1032), 1170, settings);
        Assert.Equal(HysteresisState.Idle, ontoTaskbar.State);
        Assert.True(ontoTaskbar.StateChanged);
    }
}
