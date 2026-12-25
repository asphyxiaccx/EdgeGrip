namespace EdgeGrip.Core;

public sealed class ResizeSession
{
    public const int DefaultMinWidthDp = 160;
    public const int DefaultMinHeightDp = 100;

    private readonly PointI _startCursor;
    private bool _hasRequestedTarget;
    private RectI _lastRequestedVisibleRect;

    public nint Hwnd { get; }
    public ResizeEdge Edge { get; }
    public bool IsMove { get; }
    public RectI StartWindowRect { get; }
    public RectI StartVisibleRect { get; }
    public FrameInsets Insets { get; }
    public int LearnedMinWidth { get; private set; }
    public int LearnedMinHeight { get; private set; }

    public ResizeSession(
        nint hwnd,
        ResizeEdge edge,
        RectI startVisibleRect,
        RectI startWindowRect,
        PointI startCursor,
        int dpi,
        bool isMove)
    {
        Hwnd = hwnd;
        Edge = edge;
        IsMove = isMove;
        StartVisibleRect = startVisibleRect;
        StartWindowRect = startWindowRect;
        _startCursor = startCursor;

        // inset = visibleRect - windowRect (positive for standard DWM invisible drop-shadow borders).
        Insets = new FrameInsets(
            Left: startVisibleRect.Left - startWindowRect.Left,
            Top: startVisibleRect.Top - startWindowRect.Top,
            Right: startWindowRect.Right - startVisibleRect.Right,
            Bottom: startWindowRect.Bottom - startVisibleRect.Bottom);

        LearnedMinWidth = HitZoneGeometry.ScaleDp(DefaultMinWidthDp, dpi);
        LearnedMinHeight = HitZoneGeometry.ScaleDp(DefaultMinHeightDp, dpi);
    }

    public RectI ComputeTargetVisibleRect(PointI currentCursor)
    {
        int dx = currentCursor.X - _startCursor.X;
        int dy = currentCursor.Y - _startCursor.Y;

        if (IsMove)
        {
            RectI moved = new(
                StartVisibleRect.Left + dx,
                StartVisibleRect.Top + dy,
                StartVisibleRect.Right + dx,
                StartVisibleRect.Bottom + dy);
            _lastRequestedVisibleRect = moved;
            _hasRequestedTarget = true;
            return moved;
        }

        int left = StartVisibleRect.Left;
        int top = StartVisibleRect.Top;
        int right = StartVisibleRect.Right;
        int bottom = StartVisibleRect.Bottom;

        if (ResizesLeft(Edge))
        {
            int maxLeft = right - LearnedMinWidth;
            left = Math.Min(StartVisibleRect.Left + dx, maxLeft);
        }
        else if (ResizesRight(Edge))
        {
            int minRight = left + LearnedMinWidth;
            right = Math.Max(StartVisibleRect.Right + dx, minRight);
        }

        if (ResizesTop(Edge))
        {
            int maxTop = bottom - LearnedMinHeight;
            top = Math.Min(StartVisibleRect.Top + dy, maxTop);
        }
        else if (ResizesBottom(Edge))
        {
            int minBottom = top + LearnedMinHeight;
            bottom = Math.Max(StartVisibleRect.Bottom + dy, minBottom);
        }

        RectI target = new(left, top, right, bottom);
        _lastRequestedVisibleRect = target;
        _hasRequestedTarget = true;
        return target;
    }

    public RectI ComputeTargetWindowRect(PointI currentCursor)
    {
        RectI visible = ComputeTargetVisibleRect(currentCursor);
        return visible.Inflate(Insets.Left, Insets.Top, Insets.Right, Insets.Bottom);
    }

    public void ObserveActualWindowRect(RectI actualWindowRect)
    {
        if (IsMove || !_hasRequestedTarget || actualWindowRect.IsEmpty)
        {
            return;
        }

        int actualVisibleWidth = actualWindowRect.Width - Insets.Left - Insets.Right;
        int actualVisibleHeight = actualWindowRect.Height - Insets.Top - Insets.Bottom;

        if ((ResizesLeft(Edge) || ResizesRight(Edge)) &&
            actualVisibleWidth > _lastRequestedVisibleRect.Width &&
            actualVisibleWidth > LearnedMinWidth)
        {
            LearnedMinWidth = actualVisibleWidth;
        }

        if ((ResizesTop(Edge) || ResizesBottom(Edge)) &&
            actualVisibleHeight > _lastRequestedVisibleRect.Height &&
            actualVisibleHeight > LearnedMinHeight)
        {
            LearnedMinHeight = actualVisibleHeight;
        }
    }

    private static bool ResizesLeft(ResizeEdge edge) =>
        edge is ResizeEdge.Left or ResizeEdge.TopLeft or ResizeEdge.BottomLeft;

    private static bool ResizesRight(ResizeEdge edge) =>
        edge is ResizeEdge.Right or ResizeEdge.TopRight or ResizeEdge.BottomRight;

    private static bool ResizesTop(ResizeEdge edge) =>
        edge is ResizeEdge.Top or ResizeEdge.TopLeft or ResizeEdge.TopRight;

    private static bool ResizesBottom(ResizeEdge edge) =>
        edge is ResizeEdge.Bottom or ResizeEdge.BottomLeft or ResizeEdge.BottomRight;
}
