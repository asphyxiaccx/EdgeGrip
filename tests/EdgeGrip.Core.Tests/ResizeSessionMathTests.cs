using EdgeGrip.Core;

namespace EdgeGrip.Core.Tests;

public static class ResizeSessionMathTests
{
    [TestFact]
    public static void DwmInsets_PreservedAcrossResizeAndMove()
    {
        var startVisible = new RectI(100, 100, 900, 700);
        var startWindow = new RectI(93, 100, 907, 707); // Win11 7px left/right/bottom shadow insets

        var session = new ResizeSession(1, ResizeEdge.BottomRight, startVisible, startWindow, new PointI(900, 700), 96, isMove: false);
        Assert.Equal(new FrameInsets(7, 0, 7, 7), session.Insets);
        Assert.Equal(160, session.LearnedMinWidth);
        Assert.Equal(100, session.LearnedMinHeight);

        RectI targetVis = session.ComputeTargetVisibleRect(new PointI(950, 740));
        Assert.Equal(new RectI(100, 100, 950, 740), targetVis);

        RectI targetWin = session.ComputeTargetWindowRect(new PointI(950, 740));
        Assert.Equal(new RectI(93, 100, 957, 747), targetWin);

        // Move session translates both rects identically and ignores ObserveActualWindowRect
        var moveSession = new ResizeSession(1, ResizeEdge.None, startVisible, startWindow, new PointI(500, 400), 96, isMove: true);
        Assert.Equal(new RectI(140, 130, 940, 730), moveSession.ComputeTargetVisibleRect(new PointI(540, 430)));
        Assert.Equal(new RectI(133, 130, 947, 737), moveSession.ComputeTargetWindowRect(new PointI(540, 430)));
        moveSession.ObserveActualWindowRect(new RectI(0, 0, 999, 999));
        Assert.Equal(160, moveSession.LearnedMinWidth);
    }

    [TestFact]
    public static void LeftEdgeShrink_LearnsAppMinWidthAndPinsRightAnchor()
    {
        var startVisible = new RectI(100, 100, 900, 700); // W=800
        var startWindow = new RectI(93, 100, 907, 707);   // W=814, Insets=(7,0,7,7)
        var session = new ResizeSession(1, ResizeEdge.Left, startVisible, startWindow, new PointI(100, 400), 96, isMove: false);

        // Drag left edge rightward +350px -> asks for visible width 450 (window width 464).
        RectI reqWin = session.ComputeTargetWindowRect(new PointI(450, 400));
        Assert.Equal(new RectI(443, 100, 907, 707), reqWin);

        // Simulate Chrome refusing width < 500 visible (514 window) and sliding right edge to 957!
        session.ObserveActualWindowRect(new RectI(443, 100, 957, 707));
        Assert.Equal(500, session.LearnedMinWidth);

        // Next compute (even dragging way past Right edge!) MUST pin Right rock-solid at 900 (window 907)!
        RectI pinnedVis = session.ComputeTargetVisibleRect(new PointI(1200, 400));
        Assert.Equal(new RectI(400, 100, 900, 700), pinnedVis);

        RectI pinnedWin = session.ComputeTargetWindowRect(new PointI(1200, 400));
        Assert.Equal(new RectI(393, 100, 907, 707), pinnedWin);
    }

    [TestFact]
    public static void TopLeftCornerShrink_LearnsBothMinWidthAndMinHeightAndPinsBottomRight()
    {
        // Frameless window (zero DWM insets, e.g. WeChat / Electron)
        var start = new RectI(200, 200, 1000, 800); // 800x600
        var session = new ResizeSession(2, ResizeEdge.TopLeft, start, start, new PointI(200, 200), 96, isMove: false);
        Assert.Equal(new FrameInsets(0, 0, 0, 0), session.Insets);

        // Try shrinking to 300x200
        RectI req = session.ComputeTargetWindowRect(new PointI(700, 600));
        Assert.Equal(new RectI(700, 600, 1000, 800), req);

        // App enforces min 420x310
        session.ObserveActualWindowRect(new RectI(700, 600, 1120, 910));
        Assert.Equal(420, session.LearnedMinWidth);
        Assert.Equal(310, session.LearnedMinHeight);

        // Bottom-right anchor stays pinned at (1000, 800) regardless of cursor overshoot!
        RectI pinned = session.ComputeTargetWindowRect(new PointI(1500, 1500));
        Assert.Equal(new RectI(580, 490, 1000, 800), pinned);
    }

    [TestFact]
    public static void RightAndBottomShrink_RespectsDefaultFloorScaledByDpi()
    {
        var start = new RectI(100, 100, 1100, 900);

        // 144 DPI (150%): min floor = 240 x 150 px
        var s150 = new ResizeSession(1, ResizeEdge.BottomRight, start, start, new PointI(1100, 900), 144, isMove: false);
        Assert.Equal(240, s150.LearnedMinWidth);
        Assert.Equal(150, s150.LearnedMinHeight);

        RectI clamped150 = s150.ComputeTargetVisibleRect(new PointI(50, 50));
        Assert.Equal(new RectI(100, 100, 340, 250), clamped150);

        // 192 DPI (200%): min floor = 320 x 200 px
        var s200 = new ResizeSession(1, ResizeEdge.Top, start, start, new PointI(600, 100), 192, isMove: false);
        Assert.Equal(320, s200.LearnedMinWidth);
        Assert.Equal(200, s200.LearnedMinHeight);

        RectI clampedTop = s200.ComputeTargetVisibleRect(new PointI(600, 1500));
        Assert.Equal(new RectI(100, 700, 1100, 900), clampedTop); // Bottom anchored at 900, height = 200!
    }

    [TestFact]
    public static void ExpandingWindow_DoesNotFalselyRaiseLearnedMinSize()
    {
        var start = new RectI(100, 100, 700, 500); // 600x400
        var session = new ResizeSession(1, ResizeEdge.Right, start, start, new PointI(700, 300), 96, isMove: false);

        // Request growing to 900px wide, app caps max width at 800px (smaller than requested)
        session.ComputeTargetWindowRect(new PointI(1000, 300));
        session.ObserveActualWindowRect(new RectI(100, 100, 900, 500));

        // Must NOT raise LearnedMinWidth because actual (800) <= requested (900)
        Assert.Equal(160, session.LearnedMinWidth);
    }

    [TestFact]
    public static void AllEightEdges_MoveOnlyActiveSidesAndPinOppositeAnchors()
    {
        var vis = new RectI(200, 200, 1000, 800);
        var win = new RectI(193, 200, 1007, 807);
        var startPt = new PointI(500, 500);
        var movedPt = new PointI(540, 530); // dx=+40, dy=+30

        Assert.Equal(new RectI(240, 200, 1000, 800), new ResizeSession(1, ResizeEdge.Left, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
        Assert.Equal(new RectI(200, 200, 1040, 800), new ResizeSession(1, ResizeEdge.Right, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
        Assert.Equal(new RectI(200, 230, 1000, 800), new ResizeSession(1, ResizeEdge.Top, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
        Assert.Equal(new RectI(200, 200, 1000, 830), new ResizeSession(1, ResizeEdge.Bottom, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
        Assert.Equal(new RectI(240, 230, 1000, 800), new ResizeSession(1, ResizeEdge.TopLeft, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
        Assert.Equal(new RectI(200, 230, 1040, 800), new ResizeSession(1, ResizeEdge.TopRight, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
        Assert.Equal(new RectI(240, 200, 1000, 830), new ResizeSession(1, ResizeEdge.BottomLeft, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
        Assert.Equal(new RectI(200, 200, 1040, 830), new ResizeSession(1, ResizeEdge.BottomRight, vis, win, startPt, 96, false).ComputeTargetVisibleRect(movedPt));
    }
}
