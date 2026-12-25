using EdgeGrip.Core;

namespace EdgeGrip.Core.Tests;

public static class ModifierDragStateMachineTests
{
    private static WindowSnapshot MakeWin(nint hwnd, RectI rect, int dpi = 96, bool eligible = true, bool foreground = false) =>
        new(hwnd, rect, rect, dpi, eligible, foreground, false, "app.exe");

    [TestFact]
    public static void LiteLeavesModifierButtonsUntouchedAndProStartsResize()
    {
        var machine = new ModifierDragStateMachine();
        var settings = new AppSettings { EditionMode = EditionMode.Lite };
        var windows = new[] { MakeWin(42, new RectI(100, 100, 1000, 700)) };
        var start = new PointI(900, 600);
        var moved = new PointI(915, 615);

        Assert.False(machine.OnButtonDown(ModifierButton.Left, start, true, windows, settings).ConsumeEvent);
        Assert.False(machine.OnButtonDown(ModifierButton.Right, start, true, windows, settings).ConsumeEvent);
        Assert.False(machine.OnPointerMove(moved, 96, settings).StartDrag);

        settings.EditionMode = EditionMode.Pro;
        Assert.True(machine.OnButtonDown(ModifierButton.Right, start, true, windows, settings).ConsumeEvent);
        Assert.True(machine.OnPointerMove(moved, 96, settings).StartDrag);
    }

    [TestFact]
    public static void ResolveGridEdge_All9CellsAndCenterNearestCorner()
    {
        var rect = new RectI(0, 0, 900, 600);

        // Outer 8 cells
        Assert.Equal(ResizeEdge.TopLeft, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(100, 100)));
        Assert.Equal(ResizeEdge.Top, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(450, 100)));
        Assert.Equal(ResizeEdge.TopRight, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(800, 100)));
        Assert.Equal(ResizeEdge.Left, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(100, 300)));
        Assert.Equal(ResizeEdge.Right, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(800, 300)));
        Assert.Equal(ResizeEdge.BottomLeft, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(100, 500)));
        Assert.Equal(ResizeEdge.Bottom, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(450, 500)));
        Assert.Equal(ResizeEdge.BottomRight, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(800, 500)));

        // Center cell [300..600) x [200..400): picks nearest corner, ZERO dead zone!
        Assert.Equal(ResizeEdge.TopLeft, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(350, 220)));
        Assert.Equal(ResizeEdge.TopRight, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(550, 220)));
        Assert.Equal(ResizeEdge.BottomLeft, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(350, 380)));
        Assert.Equal(ResizeEdge.BottomRight, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(550, 380)));
        Assert.Equal(ResizeEdge.BottomRight, ModifierDragStateMachine.ResolveGridEdge(rect, new PointI(450, 300))); // exact center
    }

    [TestFact]
    public static void KeyboardAlt_ShortClickReplays_ProtectsVsCodeMultiCursor()
    {
        var sm = new ModifierDragStateMachine();
        var settings = new AppSettings { ModifierKey = ModifierTrigger.Alt };
        var bgWin = MakeWin(42, new RectI(100, 100, 1000, 700), foreground: false);
        var snaps = new[] { bgWin };

        // Alt + Left click with 2px jitter (< 4dp threshold) -> MUST replay Left click!
        var down = sm.OnButtonDown(ModifierButton.Left, new PointI(500, 400), modifierActive: true, snaps, settings);
        Assert.True(down.ConsumeEvent);
        Assert.False(down.StartDrag);

        var move = sm.OnPointerMove(new PointI(502, 401), dpi: 96, settings);
        Assert.False(move.StartDrag);

        var up = sm.OnButtonUp(ModifierButton.Left, new PointI(502, 401));
        Assert.True(up.ConsumeEvent);
        Assert.True(up.ReplayClick);
        Assert.Equal(ModifierButton.Left, up.ReplayButton);
        Assert.Equal(new PointI(500, 400), up.ReplayPoint);
        Assert.False(up.SuppressAltMenu);
    }

    [TestFact]
    public static void KeyboardAlt_RightDragExceeding4Dp_StartsResizeAndSuppressesAltMenu()
    {
        var sm = new ModifierDragStateMachine();
        var settings = new AppSettings { ModifierKey = ModifierTrigger.Alt };
        var bgWin = MakeWin(42, new RectI(100, 100, 1000, 700), foreground: false);
        var snaps = new[] { bgWin };

        // Press Alt + Right in bottom-right region of a BACKGROUND window
        var down = sm.OnButtonDown(ModifierButton.Right, new PointI(900, 600), modifierActive: true, snaps, settings);
        Assert.True(down.ConsumeEvent);
        Assert.Equal((nint)42, down.TargetWindow!.Hwnd);
        Assert.Equal(ResizeEdge.BottomRight, down.Edge);

        // Move 3px (< 4dp) -> still pending
        Assert.False(sm.OnPointerMove(new PointI(903, 600), 96, settings).StartDrag);

        // Move 4px (>= 4dp) -> StartDrag Resize + SuppressAltMenu!
        var drag = sm.OnPointerMove(new PointI(904, 600), 96, settings);
        Assert.True(drag.StartDrag);
        Assert.Equal(DragActionKind.Resize, drag.ActionKind);
        Assert.Equal(ResizeEdge.BottomRight, drag.Edge);
        Assert.True(drag.SuppressAltMenu);

        // Button up -> consumes right-click (no context menu!), no click replay, SuppressAltMenu=true!
        var up = sm.OnButtonUp(ModifierButton.Right, new PointI(960, 650));
        Assert.True(up.ConsumeEvent);
        Assert.False(up.ReplayClick);
        Assert.True(up.SuppressAltMenu);
    }

    [TestFact]
    public static void SideButtonXButton1_6DpThreshold_ClickReplaysBrowserBack_DragResizes()
    {
        var sm = new ModifierDragStateMachine();
        var settings = new AppSettings { ModifierKey = ModifierTrigger.XButton1 };
        var win = MakeWin(7, new RectI(0, 0, 900, 600), foreground: true);
        var snaps = new[] { win };

        // 1) Click with 5px jitter (< 6dp) -> Replays XButton1 (browser Back)!
        var d1 = sm.OnButtonDown(ModifierButton.XButton1, new PointI(100, 300), modifierActive: false, snaps, settings);
        Assert.True(d1.ConsumeEvent);
        Assert.False(sm.OnPointerMove(new PointI(105, 300), 96, settings).StartDrag);
        var u1 = sm.OnButtonUp(ModifierButton.XButton1, new PointI(105, 300));
        Assert.True(u1.ConsumeEvent);
        Assert.True(u1.ReplayClick);
        Assert.Equal(ModifierButton.XButton1, u1.ReplayButton);

        // 2) Drag 6px (>= 6dp) -> Starts one-handed Resize, NO click replay on release!
        sm.OnButtonDown(ModifierButton.XButton1, new PointI(100, 300), modifierActive: false, snaps, settings);
        var m2 = sm.OnPointerMove(new PointI(106, 300), 96, settings);
        Assert.True(m2.StartDrag);
        Assert.Equal(DragActionKind.Resize, m2.ActionKind);
        Assert.Equal(ResizeEdge.Left, m2.Edge);
        Assert.False(m2.SuppressAltMenu);

        var u2 = sm.OnButtonUp(ModifierButton.XButton1, new PointI(150, 300));
        Assert.True(u2.ConsumeEvent);
        Assert.False(u2.ReplayClick);
    }

    [TestFact]
    public static void SideButtonPlusLeft_OneHandedMove_DoesNotReplayBackOnSideRelease()
    {
        var sm = new ModifierDragStateMachine();
        var settings = new AppSettings { ModifierKey = ModifierTrigger.XButton1 };
        var win = MakeWin(7, new RectI(0, 0, 900, 600), foreground: true);
        var snaps = new[] { win };

        // Hold XButton1, then press Left and drag >= 4dp -> Move!
        Assert.True(sm.OnButtonDown(ModifierButton.XButton1, new PointI(400, 300), false, snaps, settings).ConsumeEvent);
        Assert.True(sm.OnButtonDown(ModifierButton.Left, new PointI(400, 300), true, snaps, settings).ConsumeEvent);

        var moveStart = sm.OnPointerMove(new PointI(405, 300), 96, settings);
        Assert.True(moveStart.StartDrag);
        Assert.Equal(DragActionKind.Move, moveStart.ActionKind);

        var leftUp = sm.OnButtonUp(ModifierButton.Left, new PointI(480, 350));
        Assert.True(leftUp.ConsumeEvent);
        Assert.False(leftUp.ReplayClick);

        // Releasing XButton1 afterwards MUST NOT replay browser Back!
        var xUp = sm.OnButtonUp(ModifierButton.XButton1, new PointI(480, 350));
        Assert.True(xUp.ConsumeEvent);
        Assert.False(xUp.ReplayClick);
    }

    [TestFact]
    public static void HighDpi_ThresholdScalesAndIneligiblePassesThrough()
    {
        var sm = new ModifierDragStateMachine();
        var settings = new AppSettings { ModifierKey = ModifierTrigger.Win };
        var ineligible = MakeWin(1, new RectI(0, 0, 500, 500), dpi: 192, eligible: false);
        var eligible = MakeWin(2, new RectI(600, 0, 1400, 600), dpi: 192, eligible: true);
        var snaps = new[] { ineligible, eligible };

        // Ineligible window -> pass-through
        Assert.False(sm.OnButtonDown(ModifierButton.Right, new PointI(200, 200), true, snaps, settings).ConsumeEvent);
        // Empty desktop -> pass-through
        Assert.False(sm.OnButtonDown(ModifierButton.Right, new PointI(550, 200), true, snaps, settings).ConsumeEvent);

        // Eligible window at 192 DPI (200%): 4dp threshold = 8px!
        Assert.True(sm.OnButtonDown(ModifierButton.Left, new PointI(800, 300), true, snaps, settings).ConsumeEvent);
        Assert.False(sm.OnPointerMove(new PointI(807, 300), 192, settings).StartDrag); // 7px < 8px
        var started = sm.OnPointerMove(new PointI(808, 300), 192, settings);          // 8px >= 8px
        Assert.True(started.StartDrag);
        Assert.Equal(DragActionKind.Move, started.ActionKind);
        Assert.False(started.SuppressAltMenu); // Win trigger does not set SuppressAltMenu
    }

    [TestFact]
    public static void CtrlAltAndXButton2AndToggleFlagsAndReset()
    {
        var sm = new ModifierDragStateMachine();
        var win = MakeWin(9, new RectI(100, 100, 1000, 700), foreground: true);
        var snaps = new[] { win };

        // CtrlAlt sets SuppressAltMenu on drag
        var ctrlAlt = new AppSettings { ModifierKey = ModifierTrigger.CtrlAlt, ModifierMoveEnabled = false };
        Assert.False(sm.OnButtonDown(ModifierButton.Left, new PointI(400, 400), true, snaps, ctrlAlt).ConsumeEvent); // Move disabled
        Assert.True(sm.OnButtonDown(ModifierButton.Right, new PointI(200, 200), true, snaps, ctrlAlt).ConsumeEvent);
        var drag = sm.OnPointerMove(new PointI(205, 200), 96, ctrlAlt);
        Assert.True(drag.StartDrag);
        Assert.True(drag.SuppressAltMenu);
        sm.Reset();

        // After Reset, button up is a clean pass-through
        Assert.False(sm.OnButtonUp(ModifierButton.Right, new PointI(205, 200)).ConsumeEvent);

        // XButton2 requires 6dp threshold
        var xb2 = new AppSettings { ModifierKey = ModifierTrigger.XButton2 };
        Assert.True(sm.OnButtonDown(ModifierButton.XButton2, new PointI(500, 400), false, snaps, xb2).ConsumeEvent);
        Assert.False(sm.OnPointerMove(new PointI(505, 400), 96, xb2).StartDrag);
        var xb2Start = sm.OnPointerMove(new PointI(506, 400), 96, xb2);
        Assert.True(xb2Start.StartDrag);
        Assert.Equal(DragActionKind.Resize, xb2Start.ActionKind);
        Assert.False(xb2Start.SuppressAltMenu);
    }
}
