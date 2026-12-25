namespace EdgeGrip.Core;

public readonly record struct HitTestResult(WindowSnapshot? Window, ResizeEdge Edge, bool IsInEnterZone);

public static class HitZoneGeometry
{
    private const int DefaultEdgeInwardDp = 3;
    private const int RightEdgeInwardDp = 2;
    private const int DefaultCornerInwardDp = 6;
    private const int TopRightCornerInwardDp = 2;
    private const int DefaultCornerOutwardBonusDp = 4;
    private const int TopRightCornerOutwardBonusDp = 6;
    private const int ProtectedExitInwardMaxDp = 3;
    private const int DefaultExitInwardMaxDp = 8;

    private static readonly ResizeEdge[] CornerOrder =
    {
        ResizeEdge.TopLeft,
        ResizeEdge.TopRight,
        ResizeEdge.BottomLeft,
        ResizeEdge.BottomRight
    };

    private static readonly ResizeEdge[] EdgeOrder =
    {
        ResizeEdge.Left,
        ResizeEdge.Right,
        ResizeEdge.Top,
        ResizeEdge.Bottom
    };

    public static int ScaleDp(int dp, int dpi)
    {
        if (dp == 0)
        {
            return 0;
        }

        int effectiveDpi = dpi > 0 ? dpi : 96;
        double scaled = dp * (effectiveDpi / 96.0);
        int rounded = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
        if (rounded == 0)
        {
            return dp > 0 ? 1 : -1;
        }

        return rounded;
    }

    public static bool IsCorner(ResizeEdge edge) =>
        edge is ResizeEdge.TopLeft or ResizeEdge.TopRight or ResizeEdge.BottomLeft or ResizeEdge.BottomRight;

    public static RectI ComputeEnterRect(RectI visibleRect, ResizeEdge edge, AppSettings settings, int dpi)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (edge == ResizeEdge.None || visibleRect.IsEmpty)
        {
            return default;
        }

        if (IsCorner(edge))
        {
            var (hArm, vArm) = ComputeCornerEnterArms(visibleRect, edge, settings, dpi);
            return UnionRects(hArm, vArm);
        }

        int outward = ScaleDp(Math.Max(0, settings.OutwardHaloDp), dpi);
        int inward = ScaleDp(edge == ResizeEdge.Right ? RightEdgeInwardDp : DefaultEdgeInwardDp, dpi);
        GetClampedCornerLengths(visibleRect, settings, dpi, out int cornerLenX, out int cornerLenY);

        return edge switch
        {
            ResizeEdge.Left => new RectI(
                visibleRect.Left - outward,
                visibleRect.Top + cornerLenY,
                visibleRect.Left + inward,
                visibleRect.Bottom - cornerLenY),
            ResizeEdge.Right => new RectI(
                visibleRect.Right - inward,
                visibleRect.Top + cornerLenY,
                visibleRect.Right + outward,
                visibleRect.Bottom - cornerLenY),
            ResizeEdge.Top => new RectI(
                visibleRect.Left + cornerLenX,
                visibleRect.Top - outward,
                visibleRect.Right - cornerLenX,
                visibleRect.Top + inward),
            ResizeEdge.Bottom => new RectI(
                visibleRect.Left + cornerLenX,
                visibleRect.Bottom - inward,
                visibleRect.Right - cornerLenX,
                visibleRect.Bottom + outward),
            _ => default
        };
    }

    public static RectI ComputeExitRect(RectI visibleRect, ResizeEdge edge, AppSettings settings, int dpi)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (edge == ResizeEdge.None || visibleRect.IsEmpty)
        {
            return default;
        }

        if (IsCorner(edge))
        {
            var (hArm, vArm) = ComputeCornerExitArms(visibleRect, edge, settings, dpi);
            return UnionRects(hArm, vArm);
        }

        RectI enter = ComputeEnterRect(visibleRect, edge, settings, dpi);
        int cushionDp = Math.Max(0, settings.ExitCushionDp);
        int cushion = ScaleDp(cushionDp, dpi);
        int exitInward = ComputeExitInwardPx(edge, cushionDp, dpi);

        return edge switch
        {
            ResizeEdge.Left => new RectI(
                enter.Left - cushion,
                enter.Top - cushion,
                visibleRect.Left + exitInward,
                enter.Bottom + cushion),
            ResizeEdge.Right => new RectI(
                visibleRect.Right - exitInward,
                enter.Top - cushion,
                enter.Right + cushion,
                enter.Bottom + cushion),
            ResizeEdge.Top => new RectI(
                enter.Left - cushion,
                enter.Top - cushion,
                enter.Right + cushion,
                visibleRect.Top + exitInward),
            ResizeEdge.Bottom => new RectI(
                enter.Left - cushion,
                visibleRect.Bottom - exitInward,
                enter.Right + cushion,
                enter.Bottom + cushion),
            _ => default
        };
    }

    public static (RectI HorizontalArm, RectI VerticalArm) ComputeCornerEnterArms(
        RectI visibleRect,
        ResizeEdge corner,
        AppSettings settings,
        int dpi)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!IsCorner(corner) || visibleRect.IsEmpty)
        {
            return (default, default);
        }

        int baseOutwardDp = Math.Max(0, settings.OutwardHaloDp);
        int outwardDp = corner == ResizeEdge.TopRight
            ? baseOutwardDp + TopRightCornerOutwardBonusDp
            : baseOutwardDp + DefaultCornerOutwardBonusDp;
        int inwardDp = corner == ResizeEdge.TopRight
            ? TopRightCornerInwardDp
            : DefaultCornerInwardDp;

        int outward = ScaleDp(outwardDp, dpi);
        int inward = ScaleDp(inwardDp, dpi);
        GetClampedCornerLengths(visibleRect, settings, dpi, out int armLenX, out int armLenY);

        return BuildCornerArms(visibleRect, corner, outward, inward, armLenX, armLenY);
    }

    public static (RectI HorizontalArm, RectI VerticalArm) ComputeCornerExitArms(
        RectI visibleRect,
        ResizeEdge corner,
        AppSettings settings,
        int dpi)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!IsCorner(corner) || visibleRect.IsEmpty)
        {
            return (default, default);
        }

        int baseOutwardDp = Math.Max(0, settings.OutwardHaloDp);
        int cushionDp = Math.Max(0, settings.ExitCushionDp);
        int outwardDp = (corner == ResizeEdge.TopRight
            ? baseOutwardDp + TopRightCornerOutwardBonusDp
            : baseOutwardDp + DefaultCornerOutwardBonusDp) + cushionDp;

        int outward = ScaleDp(outwardDp, dpi);
        int cushion = ScaleDp(cushionDp, dpi);
        int exitInward = ComputeExitInwardPx(corner, cushionDp, dpi);
        GetClampedCornerLengths(visibleRect, settings, dpi, out int baseArmLenX, out int baseArmLenY);

        int armLenX = Math.Min(visibleRect.Width, baseArmLenX + cushion);
        int armLenY = Math.Min(visibleRect.Height, baseArmLenY + cushion);

        return BuildCornerArms(visibleRect, corner, outward, exitInward, armLenX, armLenY);
    }

    public static bool IsPointInEnterZone(
        RectI visibleRect,
        ResizeEdge edge,
        PointI cursor,
        AppSettings settings,
        int dpi)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (edge == ResizeEdge.None || visibleRect.IsEmpty)
        {
            return false;
        }

        if (IsCorner(edge))
        {
            var (hArm, vArm) = ComputeCornerEnterArms(visibleRect, edge, settings, dpi);
            return hArm.Contains(cursor) || vArm.Contains(cursor);
        }

        return ComputeEnterRect(visibleRect, edge, settings, dpi).Contains(cursor);
    }

    public static bool IsPointInExitZone(
        RectI visibleRect,
        ResizeEdge edge,
        PointI cursor,
        AppSettings settings,
        int dpi)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (edge == ResizeEdge.None || visibleRect.IsEmpty)
        {
            return false;
        }

        if (IsCorner(edge))
        {
            var (hArm, vArm) = ComputeCornerExitArms(visibleRect, edge, settings, dpi);
            return hArm.Contains(cursor) || vArm.Contains(cursor);
        }

        return ComputeExitRect(visibleRect, edge, settings, dpi).Contains(cursor);
    }

    public static double DistanceToEnterZonePx(
        RectI visibleRect,
        ResizeEdge edge,
        PointI cursor,
        AppSettings settings,
        int dpi)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (edge == ResizeEdge.None || visibleRect.IsEmpty)
        {
            return double.PositiveInfinity;
        }

        if (IsCorner(edge))
        {
            var (hArm, vArm) = ComputeCornerEnterArms(visibleRect, edge, settings, dpi);
            return Math.Min(DistanceToRectPx(cursor, hArm), DistanceToRectPx(cursor, vArm));
        }

        return DistanceToRectPx(cursor, ComputeEnterRect(visibleRect, edge, settings, dpi));
    }

    public static HitTestResult HitTestSnapshots(
        IReadOnlyList<WindowSnapshot> zOrderedSnapshots,
        PointI cursor,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(zOrderedSnapshots);
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.Enabled || zOrderedSnapshots.Count == 0)
        {
            return new HitTestResult(null, ResizeEdge.None, false);
        }

        // Foreground priority: if the foreground window is NOT occluded at `cursor`
        // by any higher-Z window's visible body, it gets priority on shared tiled borders
        // and its interior cannot be stolen by a non-foreground topmost window's outward halo.
        int fgIndex = FindForegroundIndex(zOrderedSnapshots);
        if (fgIndex >= 0 && !IsPointCoveredByHigherWindow(zOrderedSnapshots, fgIndex, cursor))
        {
            WindowSnapshot fg = zOrderedSnapshots[fgIndex];
            if (fg.IsEligible)
            {
                ResizeEdge fgEdge = HitTestSingleWindow(zOrderedSnapshots, fgIndex, fg, cursor, settings);
                if (fgEdge != ResizeEdge.None)
                {
                    return new HitTestResult(fg, fgEdge, true);
                }
            }

            if (fg.VisibleRect.Contains(cursor))
            {
                return new HitTestResult(null, ResizeEdge.None, false);
            }
        }

        // Strict top-to-bottom Z-order scan.
        for (int i = 0; i < zOrderedSnapshots.Count; i++)
        {
            WindowSnapshot snap = zOrderedSnapshots[i];

            if (snap.IsEligible)
            {
                ResizeEdge edge = HitTestSingleWindow(zOrderedSnapshots, i, snap, cursor, settings);
                if (edge != ResizeEdge.None)
                {
                    return new HitTestResult(snap, edge, true);
                }
            }

            // Cursor landed inside this window's interior (beyond its thin inward border):
            // stop immediately so occluded lower windows never bleed through.
            if (snap.VisibleRect.Contains(cursor))
            {
                return new HitTestResult(null, ResizeEdge.None, false);
            }
        }

        return new HitTestResult(null, ResizeEdge.None, false);
    }

    public static WindowSnapshot? FindEligibleWindowAtPoint(
        IReadOnlyList<WindowSnapshot> zOrderedSnapshots,
        PointI cursor)
    {
        ArgumentNullException.ThrowIfNull(zOrderedSnapshots);

        for (int i = 0; i < zOrderedSnapshots.Count; i++)
        {
            WindowSnapshot snap = zOrderedSnapshots[i];
            if (snap.VisibleRect.Contains(cursor))
            {
                return snap.IsEligible ? snap : null;
            }
        }

        return null;
    }

    public static bool IsPointOccludedForWindow(
        IReadOnlyList<WindowSnapshot> zOrderedSnapshots,
        nint targetHwnd,
        PointI point)
    {
        ArgumentNullException.ThrowIfNull(zOrderedSnapshots);

        int targetIndex = FindWindowIndex(zOrderedSnapshots, targetHwnd);
        if (targetIndex < 0)
        {
            return true;
        }

        return IsPointCoveredByHigherWindow(zOrderedSnapshots, targetIndex, point);
    }

    public static bool IsEdgeOccluded(
        IReadOnlyList<WindowSnapshot> zOrderedSnapshots,
        nint targetHwnd,
        ResizeEdge edge,
        PointI cursor)
    {
        ArgumentNullException.ThrowIfNull(zOrderedSnapshots);

        if (edge == ResizeEdge.None)
        {
            return false;
        }

        int targetIndex = FindWindowIndex(zOrderedSnapshots, targetHwnd);
        if (targetIndex < 0)
        {
            return true;
        }

        if (targetIndex == 0)
        {
            return false;
        }

        RectI r = zOrderedSnapshots[targetIndex].VisibleRect;
        if (r.IsEmpty)
        {
            return true;
        }

        return IsEdgeOccludedAtIndex(zOrderedSnapshots, targetIndex, r, edge, cursor);
    }

    public static RectI ClipRectAgainstHigherOccluders(
        RectI rect,
        IReadOnlyList<WindowSnapshot> zOrderedSnapshots,
        nint targetHwnd,
        ResizeEdge edge)
    {
        ArgumentNullException.ThrowIfNull(zOrderedSnapshots);

        if (rect.IsEmpty || edge == ResizeEdge.None)
        {
            return default;
        }

        int targetIndex = FindWindowIndex(zOrderedSnapshots, targetHwnd);
        if (targetIndex < 0)
        {
            return default;
        }

        if (targetIndex == 0)
        {
            return rect;
        }

        RectI targetRect = zOrderedSnapshots[targetIndex].VisibleRect;
        RectI cur = rect;

        for (int i = 0; i < targetIndex; i++)
        {
            RectI occ = zOrderedSnapshots[i].VisibleRect;
            if (!cur.Intersects(occ))
            {
                continue;
            }

            cur = ClipRectAgainstSingleOccluder(cur, occ, targetRect, edge);
            if (cur.IsEmpty)
            {
                return default;
            }
        }

        return cur;
    }

    private static ResizeEdge HitTestSingleWindow(
        IReadOnlyList<WindowSnapshot> zOrderedSnapshots,
        int snapIndex,
        WindowSnapshot snap,
        PointI cursor,
        AppSettings settings)
    {
        if (snap.VisibleRect.IsEmpty || IsPointCoveredByHigherWindow(zOrderedSnapshots, snapIndex, cursor))
        {
            return ResizeEdge.None;
        }

        // Corners always take priority over edges; skip occluded corners so unoccluded neighbors can still match.
        for (int i = 0; i < CornerOrder.Length; i++)
        {
            ResizeEdge corner = CornerOrder[i];
            if (IsPointInEnterZone(snap.VisibleRect, corner, cursor, settings, snap.Dpi) &&
                !IsEdgeOccludedAtIndex(zOrderedSnapshots, snapIndex, snap.VisibleRect, corner, cursor))
            {
                return corner;
            }
        }

        for (int i = 0; i < EdgeOrder.Length; i++)
        {
            ResizeEdge edge = EdgeOrder[i];
            if (IsPointInEnterZone(snap.VisibleRect, edge, cursor, settings, snap.Dpi) &&
                !IsEdgeOccludedAtIndex(zOrderedSnapshots, snapIndex, snap.VisibleRect, edge, cursor))
            {
                return edge;
            }
        }

        return ResizeEdge.None;
    }

    private static bool IsEdgeOccludedAtIndex(
        IReadOnlyList<WindowSnapshot> zOrderedSnapshots,
        int targetIndex,
        RectI targetVisibleRect,
        ResizeEdge edge,
        PointI cursor)
    {
        if (targetIndex <= 0)
        {
            return false;
        }

        PointI probe = GetEdgeProbePoint(targetVisibleRect, edge, cursor);
        for (int i = 0; i < targetIndex; i++)
        {
            RectI occ = zOrderedSnapshots[i].VisibleRect;
            if (occ.Contains(cursor) || occ.Contains(probe))
            {
                return true;
            }
        }

        return false;
    }

    private static RectI ClipRectAgainstSingleOccluder(RectI cur, RectI occ, RectI targetRect, ResizeEdge edge)
    {
        // Complete coverage -> empty.
        if (occ.Left <= cur.Left && occ.Right >= cur.Right &&
            occ.Top <= cur.Top && occ.Bottom >= cur.Bottom)
        {
            return default;
        }

        // 1. Primary outward trim(s): pull the outward side(s) back to the occluder boundary.
        if (IsCorner(edge))
        {
            RectI candY = edge is ResizeEdge.TopLeft or ResizeEdge.TopRight
                ? (occ.Bottom > cur.Top && occ.Bottom < cur.Bottom
                    ? new RectI(cur.Left, occ.Bottom, cur.Right, cur.Bottom)
                    : default)
                : (occ.Top > cur.Top && occ.Top < cur.Bottom
                    ? new RectI(cur.Left, cur.Top, cur.Right, occ.Top)
                    : default);

            RectI candX = edge is ResizeEdge.TopLeft or ResizeEdge.BottomLeft
                ? (occ.Right > cur.Left && occ.Right < cur.Right
                    ? new RectI(occ.Right, cur.Top, cur.Right, cur.Bottom)
                    : default)
                : (occ.Left > cur.Left && occ.Left < cur.Right
                    ? new RectI(cur.Left, cur.Top, occ.Left, cur.Bottom)
                    : default);

            RectI bestCorner = PickLargerNonEmpty(candY, candX);
            if (!bestCorner.IsEmpty)
            {
                return bestCorner;
            }
        }
        else
        {
            RectI primary = edge switch
            {
                ResizeEdge.Bottom when occ.Top > cur.Top && occ.Top < cur.Bottom =>
                    new RectI(cur.Left, cur.Top, cur.Right, occ.Top),
                ResizeEdge.Top when occ.Bottom > cur.Top && occ.Bottom < cur.Bottom =>
                    new RectI(cur.Left, occ.Bottom, cur.Right, cur.Bottom),
                ResizeEdge.Right when occ.Left > cur.Left && occ.Left < cur.Right =>
                    new RectI(cur.Left, cur.Top, occ.Left, cur.Bottom),
                ResizeEdge.Left when occ.Right > cur.Left && occ.Right < cur.Right =>
                    new RectI(occ.Right, cur.Top, cur.Right, cur.Bottom),
                _ => default
            };

            if (!primary.IsEmpty)
            {
                return primary;
            }
        }

        // 2. Fallback trims (along-edge trims for perpendicular occluders like a right sidebar clipping a bottom edge,
        // or inward-only trims when an occluder covers only the window interior and not the target edge itself).
        RectI best = default;

        // Along-edge trims for horizontal edges / inward-only trims when edge is not buried.
        if (edge is ResizeEdge.Top or ResizeEdge.Bottom)
        {
            if (occ.Left > cur.Left && occ.Left < cur.Right)
            {
                best = PickLargerNonEmpty(best, new RectI(cur.Left, cur.Top, occ.Left, cur.Bottom));
            }

            if (occ.Right > cur.Left && occ.Right < cur.Right)
            {
                best = PickLargerNonEmpty(best, new RectI(occ.Right, cur.Top, cur.Right, cur.Bottom));
            }

            if (edge == ResizeEdge.Bottom && occ.Bottom > cur.Top && occ.Bottom < cur.Bottom && occ.Bottom < targetRect.Bottom)
            {
                best = PickLargerNonEmpty(best, new RectI(cur.Left, occ.Bottom, cur.Right, cur.Bottom));
            }

            if (edge == ResizeEdge.Top && occ.Top > cur.Top && occ.Top < cur.Bottom && occ.Top > targetRect.Top)
            {
                best = PickLargerNonEmpty(best, new RectI(cur.Left, cur.Top, cur.Right, occ.Top));
            }
        }
        else if (edge is ResizeEdge.Left or ResizeEdge.Right)
        {
            if (occ.Top > cur.Top && occ.Top < cur.Bottom)
            {
                best = PickLargerNonEmpty(best, new RectI(cur.Left, cur.Top, cur.Right, occ.Top));
            }

            if (occ.Bottom > cur.Top && occ.Bottom < cur.Bottom)
            {
                best = PickLargerNonEmpty(best, new RectI(cur.Left, occ.Bottom, cur.Right, cur.Bottom));
            }

            if (edge == ResizeEdge.Right && occ.Right > cur.Left && occ.Right < cur.Right && occ.Right < targetRect.Right)
            {
                best = PickLargerNonEmpty(best, new RectI(occ.Right, cur.Top, cur.Right, cur.Bottom));
            }

            if (edge == ResizeEdge.Left && occ.Left > cur.Left && occ.Left < cur.Right && occ.Left > targetRect.Left)
            {
                best = PickLargerNonEmpty(best, new RectI(cur.Left, cur.Top, occ.Left, cur.Bottom));
            }
        }

        return best;
    }

    private static RectI PickLargerNonEmpty(RectI a, RectI b)
    {
        if (a.IsEmpty)
        {
            return b;
        }

        if (b.IsEmpty)
        {
            return a;
        }

        long areaA = (long)a.Width * a.Height;
        long areaB = (long)b.Width * b.Height;
        return areaA >= areaB ? a : b;
    }

    private static int FindWindowIndex(IReadOnlyList<WindowSnapshot> snapshots, nint hwnd)
    {
        for (int i = 0; i < snapshots.Count; i++)
        {
            if (snapshots[i].Hwnd == hwnd)
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindForegroundIndex(IReadOnlyList<WindowSnapshot> snapshots)
    {
        for (int i = 0; i < snapshots.Count; i++)
        {
            if (snapshots[i].IsForeground)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsPointCoveredByHigherWindow(
        IReadOnlyList<WindowSnapshot> snapshots,
        int targetIndex,
        PointI point)
    {
        for (int i = 0; i < targetIndex; i++)
        {
            if (snapshots[i].VisibleRect.Contains(point))
            {
                return true;
            }
        }

        return false;
    }

    private static void GetClampedCornerLengths(
        RectI visibleRect,
        AppSettings settings,
        int dpi,
        out int cornerLenX,
        out int cornerLenY)
    {
        int rawCornerLen = ScaleDp(Math.Max(1, settings.CornerLengthDp), dpi);
        cornerLenX = Math.Min(rawCornerLen, Math.Max(1, visibleRect.Width / 2));
        cornerLenY = Math.Min(rawCornerLen, Math.Max(1, visibleRect.Height / 2));
    }

    private static int ComputeExitInwardPx(ResizeEdge edge, int cushionDp, int dpi)
    {
        int enterInwardDp = edge switch
        {
            ResizeEdge.Right => RightEdgeInwardDp,
            ResizeEdge.TopRight => TopRightCornerInwardDp,
            ResizeEdge.TopLeft or ResizeEdge.BottomLeft or ResizeEdge.BottomRight => DefaultCornerInwardDp,
            _ => DefaultEdgeInwardDp
        };

        int exitInwardDp;
        if (edge is ResizeEdge.Right or ResizeEdge.TopRight)
        {
            // Strictly protected against scrollbar and Close (X) button: <= 3 dp inside visibleRect.
            exitInwardDp = Math.Min(enterInwardDp + cushionDp, ProtectedExitInwardMaxDp);
        }
        else
        {
            // Strictly clamped to <= Math.Min(ExitCushionDp, 8), while never shrinking smaller than Enter Zone.
            int capped = Math.Min(cushionDp, DefaultExitInwardMaxDp);
            exitInwardDp = Math.Max(enterInwardDp, capped);
        }

        return ScaleDp(exitInwardDp, dpi);
    }

    private static (RectI HorizontalArm, RectI VerticalArm) BuildCornerArms(
        RectI r,
        ResizeEdge corner,
        int outward,
        int inward,
        int armLenX,
        int armLenY)
    {
        int clampedInwardX = Math.Min(inward, r.Width);
        int clampedInwardY = Math.Min(inward, r.Height);

        return corner switch
        {
            ResizeEdge.TopLeft => (
                new RectI(r.Left - outward, r.Top - outward, r.Left + armLenX, r.Top + clampedInwardY),
                new RectI(r.Left - outward, r.Top - outward, r.Left + clampedInwardX, r.Top + armLenY)),
            ResizeEdge.TopRight => (
                new RectI(r.Right - armLenX, r.Top - outward, r.Right + outward, r.Top + clampedInwardY),
                new RectI(r.Right - clampedInwardX, r.Top - outward, r.Right + outward, r.Top + armLenY)),
            ResizeEdge.BottomLeft => (
                new RectI(r.Left - outward, r.Bottom - clampedInwardY, r.Left + armLenX, r.Bottom + outward),
                new RectI(r.Left - outward, r.Bottom - armLenY, r.Left + clampedInwardX, r.Bottom + outward)),
            ResizeEdge.BottomRight => (
                new RectI(r.Right - armLenX, r.Bottom - clampedInwardY, r.Right + outward, r.Bottom + outward),
                new RectI(r.Right - clampedInwardX, r.Bottom - armLenY, r.Right + outward, r.Bottom + outward)),
            _ => (default, default)
        };
    }

    private static RectI UnionRects(RectI a, RectI b)
    {
        if (a.IsEmpty)
        {
            return b;
        }

        if (b.IsEmpty)
        {
            return a;
        }

        return new RectI(
            Math.Min(a.Left, b.Left),
            Math.Min(a.Top, b.Top),
            Math.Max(a.Right, b.Right),
            Math.Max(a.Bottom, b.Bottom));
    }

    private static double DistanceToRectPx(PointI p, RectI r)
    {
        if (r.IsEmpty)
        {
            return double.PositiveInfinity;
        }

        int dx = 0;
        if (p.X < r.Left)
        {
            dx = r.Left - p.X;
        }
        else if (p.X >= r.Right)
        {
            dx = p.X - (r.Right - 1);
        }

        int dy = 0;
        if (p.Y < r.Top)
        {
            dy = r.Top - p.Y;
        }
        else if (p.Y >= r.Bottom)
        {
            dy = p.Y - (r.Bottom - 1);
        }

        if (dx == 0 && dy == 0)
        {
            return 0.0;
        }

        return Math.Sqrt((double)dx * dx + (double)dy * dy);
    }

    private static PointI GetEdgeProbePoint(RectI r, ResizeEdge edge, PointI cursor)
    {
        int maxX = Math.Max(r.Left, r.Right - 1);
        int maxY = Math.Max(r.Top, r.Bottom - 1);

        return edge switch
        {
            ResizeEdge.Left => new PointI(r.Left, Math.Clamp(cursor.Y, r.Top, maxY)),
            ResizeEdge.Right => new PointI(maxX, Math.Clamp(cursor.Y, r.Top, maxY)),
            ResizeEdge.Top => new PointI(Math.Clamp(cursor.X, r.Left, maxX), r.Top),
            ResizeEdge.Bottom => new PointI(Math.Clamp(cursor.X, r.Left, maxX), maxY),
            ResizeEdge.TopLeft => new PointI(r.Left, r.Top),
            ResizeEdge.TopRight => new PointI(maxX, r.Top),
            ResizeEdge.BottomLeft => new PointI(r.Left, maxY),
            ResizeEdge.BottomRight => new PointI(maxX, maxY),
            _ => cursor
        };
    }
}
