namespace EdgeGrip.Core;

public readonly record struct HysteresisUpdate(
    HysteresisState State,
    WindowSnapshot? TargetWindow,
    ResizeEdge Edge,
    RectI ActiveCushionRect,
    bool StateChanged
);

public sealed class HysteresisController
{
    public const int GraceDurationMs = 120;
    public const double FastEscapeVelocityDpPerSec = 900.0;
    public const double SlowDriftVelocityDpPerSec = 450.0;
    public const int PostDragCooldownMs = 150;

    private bool _hasPrevSample;
    private PointI _prevCursor;
    private long _prevTimestampMs;
    private double _prevDistToEnterPx;
    private int _fastEscapeStreak;
    private long _graceStartMs;
    private long _cooldownUntilMs;

    public HysteresisState State { get; private set; } = HysteresisState.Idle;
    public nint ActiveHwnd { get; private set; }
    public ResizeEdge ActiveEdge { get; private set; } = ResizeEdge.None;
    public RectI ActiveExitRect { get; private set; }
    public RectI ActiveVisibleRect { get; private set; }
    public int ActiveDpi { get; private set; } = 96;

    public HysteresisUpdate UpdatePointer(
        IReadOnlyList<WindowSnapshot> snapshots,
        PointI cursor,
        long timestampMs,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(settings);

        if (State == HysteresisState.Dragging)
        {
            WindowSnapshot? dragWin = FindWindowByHwnd(snapshots, ActiveHwnd, out _);
            if (dragWin is not null)
            {
                ActiveVisibleRect = dragWin.VisibleRect;
                ActiveDpi = dragWin.Dpi > 0 ? dragWin.Dpi : 96;
                RectI rawDragExit = HitZoneGeometry.ComputeExitRect(ActiveVisibleRect, ActiveEdge, settings, ActiveDpi);
                ActiveExitRect = HitZoneGeometry.ClipRectAgainstHigherOccluders(rawDragExit, snapshots, ActiveHwnd, ActiveEdge);
            }

            RecordSample(cursor, timestampMs, 0.0);
            return new HysteresisUpdate(HysteresisState.Dragging, dragWin, ActiveEdge, ActiveExitRect, false);
        }

        if (!settings.Enabled)
        {
            bool changed = State != HysteresisState.Idle;
            ResetToIdleInternal();
            RecordSample(cursor, timestampMs, 0.0);
            return new HysteresisUpdate(HysteresisState.Idle, null, ResizeEdge.None, default, changed);
        }

        if (State == HysteresisState.Cooldown)
        {
            if (timestampMs < _cooldownUntilMs)
            {
                RecordSample(cursor, timestampMs, 0.0);
                return new HysteresisUpdate(HysteresisState.Cooldown, null, ResizeEdge.None, default, false);
            }

            // Cooldown expired -> evaluate as Idle (marking StateChanged = true).
            ResetToIdleInternal();
            return EvaluateFromIdle(snapshots, cursor, timestampMs, settings, cameFromOtherState: true);
        }

        if (State == HysteresisState.Idle)
        {
            return EvaluateFromIdle(snapshots, cursor, timestampMs, settings, cameFromOtherState: false);
        }

        if (State == HysteresisState.Engaged)
        {
            return EvaluateFromEngaged(snapshots, cursor, timestampMs, settings);
        }

        // State == HysteresisState.Grace
        return EvaluateFromGrace(snapshots, cursor, timestampMs, settings);
    }

    public bool CanStartBorderDrag(PointI cursor, long timestampMs)
    {
        if (ActiveHwnd == 0 || ActiveEdge == ResizeEdge.None)
        {
            return false;
        }

        if (State == HysteresisState.Engaged)
        {
            return true;
        }

        if (State == HysteresisState.Grace)
        {
            long elapsed = timestampMs - _graceStartMs;
            return elapsed >= 0 &&
                   elapsed <= GraceDurationMs &&
                   !ActiveVisibleRect.Contains(cursor);
        }

        return false;
    }

    public void EnterDragging()
    {
        State = HysteresisState.Dragging;
        _fastEscapeStreak = 0;
    }

    public void ExitDragging(long timestampMs)
    {
        EnterCooldown(timestampMs, PostDragCooldownMs);
    }

    public void CancelToIdle()
    {
        ResetToIdleInternal();
    }

    public void EnterCooldown(long timestampMs, int durationMs = 250)
    {
        ResetToIdleInternal();
        if (durationMs > 0)
        {
            State = HysteresisState.Cooldown;
            _cooldownUntilMs = timestampMs + durationMs;
        }
    }

    private HysteresisUpdate EvaluateFromIdle(
        IReadOnlyList<WindowSnapshot> snapshots,
        PointI cursor,
        long timestampMs,
        AppSettings settings,
        bool cameFromOtherState)
    {
        HitTestResult hit = HitZoneGeometry.HitTestSnapshots(snapshots, cursor, settings);
        if (hit.IsInEnterZone && hit.Window is not null && hit.Edge != ResizeEdge.None)
        {
            return EngageTarget(snapshots, hit.Window, hit.Edge, cursor, timestampMs, settings, cameFromOtherState);
        }

        RecordSample(cursor, timestampMs, 0.0);
        return new HysteresisUpdate(HysteresisState.Idle, null, ResizeEdge.None, default, cameFromOtherState);
    }

    private HysteresisUpdate EvaluateFromEngaged(
        IReadOnlyList<WindowSnapshot> snapshots,
        PointI cursor,
        long timestampMs,
        AppSettings settings)
    {
        WindowSnapshot? activeWin = FindWindowByHwnd(snapshots, ActiveHwnd, out int activeIndex);
        if (activeWin is null || !activeWin.IsEligible || activeWin.VisibleRect.IsEmpty)
        {
            return DropOrReengage(snapshots, cursor, timestampMs, settings);
        }

        int dpi = activeWin.Dpi > 0 ? activeWin.Dpi : 96;
        ActiveVisibleRect = activeWin.VisibleRect;
        ActiveDpi = dpi;

        RectI rawExitRect = HitZoneGeometry.ComputeExitRect(activeWin.VisibleRect, ActiveEdge, settings, dpi);
        RectI clippedExitRect = HitZoneGeometry.ClipRectAgainstHigherOccluders(rawExitRect, snapshots, ActiveHwnd, ActiveEdge);

        // If cursor or edge is occluded by a higher-Z window (e.g., taskbar / topmost sidebar),
        // or the entire exit cushion was clipped away, immediately drop to Idle (0 ms Grace).
        if (IsOccludedByHigherWindow(snapshots, activeIndex, cursor) ||
            HitZoneGeometry.IsEdgeOccluded(snapshots, ActiveHwnd, ActiveEdge, cursor) ||
            clippedExitRect.IsEmpty)
        {
            return DropOrReengage(snapshots, cursor, timestampMs, settings);
        }

        ActiveExitRect = clippedExitRect;

        // Smooth edge <-> corner switch on the same window (e.g., sliding along an edge into a corner).
        HitTestResult hit = HitZoneGeometry.HitTestSnapshots(snapshots, cursor, settings);
        if (hit.IsInEnterZone && hit.Window is not null && hit.Edge != ResizeEdge.None)
        {
            if (hit.Window.Hwnd == ActiveHwnd && hit.Edge != ActiveEdge)
            {
                return EngageTarget(snapshots, hit.Window, hit.Edge, cursor, timestampMs, settings, cameFromOtherState: true);
            }

            // If cursor left our Enter Zone and directly entered a higher-priority window's Enter Zone (e.g., foreground),
            // switch immediately so foreground priority is honored.
            if (hit.Window.Hwnd != ActiveHwnd &&
                !(HitZoneGeometry.IsPointInEnterZone(activeWin.VisibleRect, ActiveEdge, cursor, settings, dpi) && ActiveExitRect.Contains(cursor)))
            {
                return EngageTarget(snapshots, hit.Window, hit.Edge, cursor, timestampMs, settings, cameFromOtherState: true);
            }
        }

        bool inEnter = HitZoneGeometry.IsPointInEnterZone(activeWin.VisibleRect, ActiveEdge, cursor, settings, dpi) &&
                       ActiveExitRect.Contains(cursor);
        if (inEnter)
        {
            _fastEscapeStreak = 0;
            RecordSample(cursor, timestampMs, 0.0);
            return new HysteresisUpdate(HysteresisState.Engaged, activeWin, ActiveEdge, ActiveExitRect, false);
        }

        double speedDpPerSec = ComputeSpeedDpPerSec(cursor, timestampMs, dpi);
        double curDistToEnterPx = HitZoneGeometry.DistanceToEnterZonePx(activeWin.VisibleRect, ActiveEdge, cursor, settings, dpi);

        bool inExit = HitZoneGeometry.IsPointInExitZone(activeWin.VisibleRect, ActiveEdge, cursor, settings, dpi) &&
                      ActiveExitRect.Contains(cursor);
        if (inExit)
        {
            // Fast-Escape: 2 consecutive frames moving strictly further away from Enter Zone at > 900 dp/s.
            bool movingAway = _hasPrevSample && curDistToEnterPx > _prevDistToEnterPx;
            if (movingAway && speedDpPerSec > FastEscapeVelocityDpPerSec)
            {
                _fastEscapeStreak++;
            }
            else
            {
                _fastEscapeStreak = 0;
            }

            RecordSample(cursor, timestampMs, curDistToEnterPx);

            if (_fastEscapeStreak >= 2)
            {
                ResetToIdleInternal();
                return new HysteresisUpdate(HysteresisState.Idle, null, ResizeEdge.None, default, true);
            }

            return new HysteresisUpdate(HysteresisState.Engaged, activeWin, ActiveEdge, ActiveExitRect, false);
        }

        // Cursor left Exit Cushion.
        RecordSample(cursor, timestampMs, curDistToEnterPx);

        // Rule: crossing inward into the window OR leaving at > 450 dp/s -> immediate Idle (0 ms grace).
        if (activeWin.VisibleRect.Contains(cursor) || speedDpPerSec > SlowDriftVelocityDpPerSec)
        {
            ResetToIdleInternal();
            return new HysteresisUpdate(HysteresisState.Idle, null, ResizeEdge.None, default, true);
        }

        // Slow outward micro-drift (<= 450 dp/s, outside ActiveVisibleRect): enter 120 ms Grace.
        State = HysteresisState.Grace;
        _graceStartMs = timestampMs;
        _fastEscapeStreak = 0;
        return new HysteresisUpdate(HysteresisState.Grace, activeWin, ActiveEdge, ActiveExitRect, true);
    }

    private HysteresisUpdate EvaluateFromGrace(
        IReadOnlyList<WindowSnapshot> snapshots,
        PointI cursor,
        long timestampMs,
        AppSettings settings)
    {
        WindowSnapshot? activeWin = FindWindowByHwnd(snapshots, ActiveHwnd, out int activeIndex);
        if (activeWin is null || !activeWin.IsEligible || activeWin.VisibleRect.IsEmpty)
        {
            return DropOrReengage(snapshots, cursor, timestampMs, settings);
        }

        int dpi = activeWin.Dpi > 0 ? activeWin.Dpi : 96;
        ActiveVisibleRect = activeWin.VisibleRect;
        ActiveDpi = dpi;

        RectI rawExitRect = HitZoneGeometry.ComputeExitRect(activeWin.VisibleRect, ActiveEdge, settings, dpi);
        RectI clippedExitRect = HitZoneGeometry.ClipRectAgainstHigherOccluders(rawExitRect, snapshots, ActiveHwnd, ActiveEdge);

        // Entering window interior, being occluded (e.g., moving onto taskbar/sidebar), or empty clipped cushion
        // immediately cancels Grace (0 ms protection).
        if (activeWin.VisibleRect.Contains(cursor) ||
            IsOccludedByHigherWindow(snapshots, activeIndex, cursor) ||
            HitZoneGeometry.IsEdgeOccluded(snapshots, ActiveHwnd, ActiveEdge, cursor) ||
            clippedExitRect.IsEmpty)
        {
            return DropOrReengage(snapshots, cursor, timestampMs, settings);
        }

        ActiveExitRect = clippedExitRect;

        long elapsed = timestampMs - _graceStartMs;
        if (elapsed < 0 || elapsed > GraceDurationMs)
        {
            return DropOrReengage(snapshots, cursor, timestampMs, settings);
        }

        // Within 120 ms Grace: drifting back into clipped Exit Cushion seamlessly restores Engaged.
        if (HitZoneGeometry.IsPointInExitZone(activeWin.VisibleRect, ActiveEdge, cursor, settings, dpi) &&
            ActiveExitRect.Contains(cursor))
        {
            // Also allow smooth switch if cursor re-entered via a different edge/corner on the same window.
            HitTestResult hit = HitZoneGeometry.HitTestSnapshots(snapshots, cursor, settings);
            if (hit.IsInEnterZone && hit.Window is not null && hit.Window.Hwnd == ActiveHwnd && hit.Edge != ActiveEdge)
            {
                return EngageTarget(snapshots, hit.Window, hit.Edge, cursor, timestampMs, settings, cameFromOtherState: true);
            }

            State = HysteresisState.Engaged;
            _fastEscapeStreak = 0;
            double dist = HitZoneGeometry.DistanceToEnterZonePx(activeWin.VisibleRect, ActiveEdge, cursor, settings, dpi);
            RecordSample(cursor, timestampMs, dist);
            return new HysteresisUpdate(HysteresisState.Engaged, activeWin, ActiveEdge, ActiveExitRect, true);
        }

        // If cursor entered another edge/window's Enter Zone during Grace, engage it.
        HitTestResult otherHit = HitZoneGeometry.HitTestSnapshots(snapshots, cursor, settings);
        if (otherHit.IsInEnterZone && otherHit.Window is not null && otherHit.Edge != ResizeEdge.None)
        {
            return EngageTarget(snapshots, otherHit.Window, otherHit.Edge, cursor, timestampMs, settings, cameFromOtherState: true);
        }

        double curDist = HitZoneGeometry.DistanceToEnterZonePx(activeWin.VisibleRect, ActiveEdge, cursor, settings, dpi);
        RecordSample(cursor, timestampMs, curDist);
        return new HysteresisUpdate(HysteresisState.Grace, activeWin, ActiveEdge, ActiveExitRect, false);
    }

    private HysteresisUpdate EngageTarget(
        IReadOnlyList<WindowSnapshot> snapshots,
        WindowSnapshot window,
        ResizeEdge edge,
        PointI cursor,
        long timestampMs,
        AppSettings settings,
        bool cameFromOtherState)
    {
        int dpi = window.Dpi > 0 ? window.Dpi : 96;
        RectI rawExitRect = HitZoneGeometry.ComputeExitRect(window.VisibleRect, edge, settings, dpi);
        RectI clippedExitRect = HitZoneGeometry.ClipRectAgainstHigherOccluders(rawExitRect, snapshots, window.Hwnd, edge);

        if (HitZoneGeometry.IsPointOccludedForWindow(snapshots, window.Hwnd, cursor) ||
            HitZoneGeometry.IsEdgeOccluded(snapshots, window.Hwnd, edge, cursor) ||
            clippedExitRect.IsEmpty ||
            !clippedExitRect.Contains(cursor))
        {
            ResetToIdleInternal();
            RecordSample(cursor, timestampMs, 0.0);
            return new HysteresisUpdate(HysteresisState.Idle, null, ResizeEdge.None, default, cameFromOtherState);
        }

        State = HysteresisState.Engaged;
        ActiveHwnd = window.Hwnd;
        ActiveEdge = edge;
        ActiveVisibleRect = window.VisibleRect;
        ActiveDpi = dpi;
        ActiveExitRect = clippedExitRect;
        _fastEscapeStreak = 0;

        double dist = HitZoneGeometry.DistanceToEnterZonePx(window.VisibleRect, edge, cursor, settings, dpi);
        RecordSample(cursor, timestampMs, dist);
        return new HysteresisUpdate(HysteresisState.Engaged, window, edge, ActiveExitRect, true);
    }

    private HysteresisUpdate DropOrReengage(
        IReadOnlyList<WindowSnapshot> snapshots,
        PointI cursor,
        long timestampMs,
        AppSettings settings)
    {
        ResetToIdleInternal();
        return EvaluateFromIdle(snapshots, cursor, timestampMs, settings, cameFromOtherState: true);
    }

    private void ResetToIdleInternal()
    {
        State = HysteresisState.Idle;
        ActiveHwnd = 0;
        ActiveEdge = ResizeEdge.None;
        ActiveExitRect = default;
        ActiveVisibleRect = default;
        ActiveDpi = 96;
        _fastEscapeStreak = 0;
        _graceStartMs = 0;
        _cooldownUntilMs = 0;
    }

    private void RecordSample(PointI cursor, long timestampMs, double distToEnterPx)
    {
        _hasPrevSample = true;
        _prevCursor = cursor;
        _prevTimestampMs = timestampMs;
        _prevDistToEnterPx = distToEnterPx;
    }

    private double ComputeSpeedDpPerSec(PointI cursor, long timestampMs, int dpi)
    {
        if (!_hasPrevSample)
        {
            return 0.0;
        }

        long dtMs = timestampMs - _prevTimestampMs;
        if (dtMs <= 0)
        {
            return 0.0;
        }

        double dx = cursor.X - _prevCursor.X;
        double dy = cursor.Y - _prevCursor.Y;
        double distPx = Math.Sqrt(dx * dx + dy * dy);
        double scale = (dpi > 0 ? dpi : 96) / 96.0;
        double distDp = distPx / scale;
        return distDp * 1000.0 / dtMs;
    }

    private static WindowSnapshot? FindWindowByHwnd(
        IReadOnlyList<WindowSnapshot> snapshots,
        nint hwnd,
        out int index)
    {
        for (int i = 0; i < snapshots.Count; i++)
        {
            if (snapshots[i].Hwnd == hwnd)
            {
                index = i;
                return snapshots[i];
            }
        }

        index = -1;
        return null;
    }

    private static bool IsOccludedByHigherWindow(
        IReadOnlyList<WindowSnapshot> snapshots,
        int targetIndex,
        PointI cursor)
    {
        for (int i = 0; i < targetIndex; i++)
        {
            if (snapshots[i].VisibleRect.Contains(cursor))
            {
                return true;
            }
        }

        return false;
    }
}
