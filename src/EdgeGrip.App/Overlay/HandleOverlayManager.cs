using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;
using EdgeGrip.App.Services;
using EdgeGrip.Core;
using Microsoft.Win32;

namespace EdgeGrip.App.Overlay;

/// <summary>
/// Dual-layer Fluent overlay manager implementing IOverlayHost:
/// 1. Ambient Corner Layer (WS_EX_TRANSPARENT, click-through) for PersistentCorners mode.
/// 2. Active Interactive Handle Layer (alpha=1 cushion backing + anti-aliased Win11 Fluent handle)
///    with native WM_SETCURSOR and smooth 60fps 90ms fade-in animation.
/// </summary>
public sealed class HandleOverlayManager : IOverlayHost
{
    private const double FadeDurationMs = 90.0;
    private const int MaxOverlayDimensionPx = 8192;
    private static readonly Color DefaultAccentColor = Color.FromArgb(0x00, 0x78, 0xD4);

    private readonly LayeredOverlayWindow _ambientWindow;
    private readonly LayeredOverlayWindow _activeWindow;
    private readonly System.Windows.Forms.Timer _fadeTimer;

    private bool _disposed;

    // Active handle state & animation tracking
    private bool _activeVisible;
    private ActiveHandleState _currentActiveState;
    private AppSettings? _currentActiveSettings;
    private long _fadeStartTimestamp;
    private float _fadeProgress = 1.0f;
    private PointI _lastRenderedEdgeCursor;
    private Color _lastActiveAccent;
    private double _lastActiveOpacity;
    private int _lastActiveCornerLengthDp;

    // Ambient corner deduplication cache
    private bool _ambientVisible;
    private nint _lastAmbientHwnd;
    private RectI _lastAmbientRect;
    private int _lastAmbientDpi;
    private double _lastAmbientOpacity;
    private int _lastAmbientCornerLengthDp;
    private Color _lastAmbientAccent;

    // Accent color registry cache (refreshed every 5s)
    private Color _cachedSystemAccent = DefaultAccentColor;
    private long _lastAccentReadTimestamp;

    public event Action<PointI>? ActiveHandleLeftButtonDown;

    public HandleOverlayManager()
    {
        // Create Ambient first, then Active, so Active naturally sits above Ambient in topmost Z-order.
        _ambientWindow = new LayeredOverlayWindow(isClickThrough: true);
        _activeWindow = new LayeredOverlayWindow(isClickThrough: false);
        _activeWindow.LeftButtonDown += OnActiveWindowLeftButtonDown;

        _fadeTimer = new System.Windows.Forms.Timer
        {
            Interval = 16 // ~60fps
        };
        _fadeTimer.Tick += OnFadeTimerTick;
    }

    public void UpdateActiveHandle(ActiveHandleState state, AppSettings settings)
    {
        if (_disposed)
            return;

        if (!state.Visible || state.Edge == ResizeEdge.None || state.InteractiveBounds.IsEmpty || state.TargetVisibleRect.IsEmpty)
        {
            HideActiveImmediate();
            return;
        }

        Color accent = ResolveAccentColor(settings);
        bool isNewTargetOrEdge = !_activeVisible
            || _currentActiveState.TargetHwnd != state.TargetHwnd
            || _currentActiveState.Edge != state.Edge;

        bool visualChanged = isNewTargetOrEdge
            || _currentActiveState.TargetVisibleRect != state.TargetVisibleRect
            || _currentActiveState.InteractiveBounds != state.InteractiveBounds
            || _currentActiveState.Dpi != state.Dpi
            || _currentActiveState.IsDragging != state.IsDragging
            || Math.Abs(_lastActiveOpacity - settings.HandleOpacity) > 0.001
            || _lastActiveAccent != accent
            || _lastActiveCornerLengthDp != settings.CornerLengthDp;

        if (!visualChanged && IsEdgeHandle(state.Edge))
        {
            int delta = state.Edge is ResizeEdge.Left or ResizeEdge.Right
                ? Math.Abs(state.Cursor.Y - _lastRenderedEdgeCursor.Y)
                : Math.Abs(state.Cursor.X - _lastRenderedEdgeCursor.X);

            if (delta >= 1)
            {
                visualChanged = true;
            }
        }

        _currentActiveState = state;
        _currentActiveSettings = settings;
        _activeWindow.CursorEdge = state.Edge;

        if (isNewTargetOrEdge)
        {
            _activeVisible = true;
            if (state.IsDragging)
            {
                // Immediate full visibility when jumping straight into drag (e.g. modifier drag)
                _fadeProgress = 1.0f;
                _fadeTimer.Stop();
            }
            else
            {
                _fadeStartTimestamp = Stopwatch.GetTimestamp();
                _fadeProgress = 0.20f; // Crisp initial frame so handle feels instant, then smoothly completes over 90ms
                _fadeTimer.Start();
            }
            visualChanged = true;
        }

        if (visualChanged)
        {
            RenderActiveHandle(state, settings, accent, EaseOutCubic(_fadeProgress));
        }
    }

    public void UpdateAmbientTarget(WindowSnapshot? foregroundEligible, AppSettings settings)
    {
        if (_disposed)
            return;

        if (!settings.Enabled
            || settings.DisplayMode != HandleDisplayMode.PersistentCorners
            || foregroundEligible is null
            || !foregroundEligible.IsEligible
            || foregroundEligible.VisibleRect.IsEmpty)
        {
            HideAmbient();
            return;
        }

        Color accent = ResolveAccentColor(settings);
        int dpi = foregroundEligible.Dpi > 0 ? foregroundEligible.Dpi : 96;

        if (_ambientVisible
            && _lastAmbientHwnd == foregroundEligible.Hwnd
            && _lastAmbientRect == foregroundEligible.VisibleRect
            && _lastAmbientDpi == dpi
            && Math.Abs(_lastAmbientOpacity - settings.AmbientCornerOpacity) < 0.001
            && _lastAmbientCornerLengthDp == settings.CornerLengthDp
            && _lastAmbientAccent == accent)
        {
            return;
        }

        RenderAmbientCorners(foregroundEligible.VisibleRect, dpi, settings, accent);

        _ambientVisible = true;
        _lastAmbientHwnd = foregroundEligible.Hwnd;
        _lastAmbientRect = foregroundEligible.VisibleRect;
        _lastAmbientDpi = dpi;
        _lastAmbientOpacity = settings.AmbientCornerOpacity;
        _lastAmbientCornerLengthDp = settings.CornerLengthDp;
        _lastAmbientAccent = accent;
    }

    /// <summary>
    /// Synchronous same-thread fast hide (~0.02ms, zero GDI allocation).
    /// </summary>
    public void HideActiveImmediate()
    {
        if (_disposed)
            return;

        if (_fadeTimer.Enabled)
        {
            _fadeTimer.Stop();
        }

        _activeVisible = false;
        _fadeProgress = 0f;
        _activeWindow.HideImmediate();
    }

    public void HideAll()
    {
        if (_disposed)
            return;

        HideActiveImmediate();
        HideAmbient();
    }

    private void HideAmbient()
    {
        if (_ambientVisible)
        {
            _ambientVisible = false;
            _lastAmbientHwnd = IntPtr.Zero;
            _ambientWindow.HideImmediate();
        }
    }

    private void OnActiveWindowLeftButtonDown(PointI screenCursor)
    {
        ActiveHandleLeftButtonDown?.Invoke(screenCursor);
    }

    private void OnFadeTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || !_activeVisible || _currentActiveSettings is null)
        {
            _fadeTimer.Stop();
            return;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(_fadeStartTimestamp).TotalMilliseconds;
        double linear = Math.Clamp(elapsedMs / FadeDurationMs, 0.0, 1.0);
        _fadeProgress = (float)linear;

        Color accent = ResolveAccentColor(_currentActiveSettings);
        RenderActiveHandle(_currentActiveState, _currentActiveSettings, accent, EaseOutCubic(_fadeProgress));

        if (linear >= 1.0)
        {
            _fadeTimer.Stop();
        }
    }

    private void RenderActiveHandle(ActiveHandleState state, AppSettings settings, Color accent, float fadeFactor)
    {
        int dpi = state.Dpi > 0 ? state.Dpi : 96;
        float scale = dpi / 96f;

        // Strictly constrain the Active overlay window to state.InteractiveBounds (already clipped by
        // EdgeGrip.Core against higher-Z occluders such as the Windows Taskbar or topmost sidebars).
        // This guarantees ZERO alpha > 0 pixels (backing, handle, or glow) can ever spill onto occluders.
        RectI cushion = state.InteractiveBounds;
        int left = cushion.Left;
        int top = cushion.Top;
        int width = cushion.Width;
        int height = cushion.Height;
        if (width <= 0 || height <= 0 || width > MaxOverlayDimensionPx || height > MaxOverlayDimensionPx)
        {
            HideActiveImmediate();
            return;
        }

        float baseOpacity = (float)Math.Clamp(settings.HandleOpacity, 0.30, 1.0);
        if (state.IsDragging)
        {
            baseOpacity = Math.Min(1.0f, baseOpacity + 0.12f);
        }
        float effectiveAlpha = Math.Clamp(baseOpacity * fadeFactor, 0.0f, 1.0f);

        Color handleAccent = state.IsDragging ? BlendWithWhite(accent, 0.22f) : accent;
        bool isCorner = HitZoneGeometry.IsCorner(state.Edge);

        RectI hArm = default;
        RectI vArm = default;
        if (isCorner)
        {
            var (rawHArm, rawVArm) = HitZoneGeometry.ComputeCornerExitArms(state.TargetVisibleRect, state.Edge, settings, dpi);
            hArm = IntersectRects(rawHArm, cushion);
            vArm = IntersectRects(rawVArm, cushion);
            if (hArm.IsEmpty && vArm.IsEmpty)
            {
                HideActiveImmediate();
                return;
            }
        }

        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SetClip(new Rectangle(0, 0, width, height));

            // Step 1: Fill the exact interactive cushion with alpha = 1 so the entire unoccluded
            // anti-jitter cushion displays the native resize cursor and accepts left clicks.
            // For corners, fill ONLY the two L-arms intersected with state.InteractiveBounds so BOTH
            // higher-Z occluders (taskbar/sidebars) AND the protected interior (TopRight Close X)
            // remain 100% alpha = 0 click-through!
            g.CompositingMode = CompositingMode.SourceCopy;
            using (var cushionBrush = new SolidBrush(Color.FromArgb(1, 0, 0, 0)))
            {
                if (isCorner)
                {
                    FillRectIfNonEmpty(g, cushionBrush, hArm, left, top);
                    FillRectIfNonEmpty(g, cushionBrush, vArm, left, top);
                }
                else
                {
                    g.FillRectangle(cushionBrush, 0, 0, width, height);
                }
            }

            // Step 2: Render crisp anti-aliased Windows 11 Fluent handle clipped strictly inside the
            // authorized interactive region (L-arm union for corners, InteractiveBounds for edges).
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (IsEdgeHandle(state.Edge))
            {
                DrawEdgePill(g, state, cushion, left, top, scale, handleAccent, effectiveAlpha);
            }
            else
            {
                using var cornerClip = new Region();
                cornerClip.MakeEmpty();
                if (!hArm.IsEmpty)
                {
                    cornerClip.Union(new Rectangle(hArm.Left - left, hArm.Top - top, hArm.Width, hArm.Height));
                }
                if (!vArm.IsEmpty)
                {
                    cornerClip.Union(new Rectangle(vArm.Left - left, vArm.Top - top, vArm.Width, vArm.Height));
                }
                g.SetClip(cornerClip, CombineMode.Replace);

                DrawCornerBracket(
                    g,
                    state.TargetVisibleRect,
                    state.Edge,
                    left,
                    top,
                    scale,
                    Math.Max(18, settings.CornerLengthDp),
                    strokeThicknessDp: state.IsDragging ? 7.0f : 5.5f,
                    outwardOffsetDp: 4.0f,
                    handleAccent,
                    effectiveAlpha,
                    isAmbient: false,
                    clipBounds: cushion);
            }
        }

        _activeWindow.RenderBitmap(bitmap, left, top, masterAlpha: 255);

        _lastRenderedEdgeCursor = state.Cursor;
        _lastActiveAccent = accent;
        _lastActiveOpacity = settings.HandleOpacity;
        _lastActiveCornerLengthDp = settings.CornerLengthDp;
    }

    private void RenderAmbientCorners(RectI visibleRect, int dpi, AppSettings settings, Color accent)
    {
        float scale = dpi / 96f;
        int margin = Math.Max(8, (int)Math.Ceiling(14f * scale));

        int left = visibleRect.Left - margin;
        int top = visibleRect.Top - margin;
        int width = visibleRect.Width + margin * 2;
        int height = visibleRect.Height + margin * 2;

        if (width <= 0 || height <= 0 || width > MaxOverlayDimensionPx || height > MaxOverlayDimensionPx)
        {
            HideAmbient();
            return;
        }

        float opacity = (float)Math.Clamp(settings.AmbientCornerOpacity, 0.10, 0.80);
        int armLengthDp = Math.Clamp(settings.CornerLengthDp - 4, 14, 24);

        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            DrawCornerBracket(g, visibleRect, ResizeEdge.TopLeft, left, top, scale, armLengthDp, 3.5f, 3.5f, accent, opacity, isAmbient: true);
            DrawCornerBracket(g, visibleRect, ResizeEdge.TopRight, left, top, scale, armLengthDp, 3.5f, 3.5f, accent, opacity, isAmbient: true);
            DrawCornerBracket(g, visibleRect, ResizeEdge.BottomLeft, left, top, scale, armLengthDp, 3.5f, 3.5f, accent, opacity, isAmbient: true);
            DrawCornerBracket(g, visibleRect, ResizeEdge.BottomRight, left, top, scale, armLengthDp, 3.5f, 3.5f, accent, opacity, isAmbient: true);
        }

        _ambientWindow.RenderBitmap(bitmap, left, top, masterAlpha: 255);
    }

    private static RectangleF ComputeEdgePillScreenRect(ActiveHandleState state, RectI cushion, float scale)
    {
        RectI vr = state.TargetVisibleRect;
        float thickness = (state.IsDragging ? 7.5f : 6.0f) * scale;
        float gap = 2.0f * scale;
        float desiredLength = 44.0f * scale;
        float endMargin = 10.0f * scale;
        float edgePad = 1.0f * scale;

        if (state.Edge is ResizeEdge.Left or ResizeEdge.Right)
        {
            float cushionW = cushion.Width;
            if (cushionW <= 1f)
                return RectangleF.Empty;

            float x = state.Edge == ResizeEdge.Left
                ? vr.Left - gap - thickness
                : vr.Right + gap;

            // If outward side is clipped by a higher-Z occluder (e.g. taskbar/sidebar) or tight cushion,
            // tuck the pill cleanly inward inside InteractiveBounds without ever spilling outside.
            if (x < cushion.Left + edgePad || x + thickness > cushion.Right - edgePad)
            {
                float maxFit = Math.Max(2.0f, cushionW - edgePad * 2f);
                thickness = Math.Min(thickness, Math.Min(cushionW, maxFit));
                float maxX = Math.Max(cushion.Left, cushion.Right - thickness);
                x = state.Edge == ResizeEdge.Left
                    ? Math.Clamp(cushion.Left + edgePad, cushion.Left, maxX)
                    : Math.Clamp(cushion.Right - edgePad - thickness, cushion.Left, maxX);
            }

            float topBound = Math.Max(vr.Top + endMargin, cushion.Top + edgePad);
            float bottomBound = Math.Min(vr.Bottom - endMargin, cushion.Bottom - edgePad);
            if (bottomBound - topBound < 4f * scale)
            {
                topBound = cushion.Top + edgePad;
                bottomBound = cushion.Bottom - edgePad;
                if (bottomBound - topBound <= 1f)
                {
                    topBound = cushion.Top;
                    bottomBound = cushion.Bottom;
                }
            }

            float span = Math.Max(0f, bottomBound - topBound);
            if (span <= 1f)
                return RectangleF.Empty;

            float length = Math.Min(desiredLength, span);
            float minCenter = topBound + length * 0.5f;
            float maxCenter = bottomBound - length * 0.5f;
            float centerY = minCenter <= maxCenter
                ? Math.Clamp(state.Cursor.Y, minCenter, maxCenter)
                : (topBound + bottomBound) * 0.5f;

            return new RectangleF(x, centerY - length * 0.5f, thickness, length);
        }
        else
        {
            float cushionH = cushion.Height;
            if (cushionH <= 1f)
                return RectangleF.Empty;

            float y = state.Edge == ResizeEdge.Top
                ? vr.Top - gap - thickness
                : vr.Bottom + gap;

            // If outward side is clipped (e.g. window flush against Windows Taskbar below),
            // tuck the pill gracefully inward right along the visible window border inside InteractiveBounds.
            if (y < cushion.Top + edgePad || y + thickness > cushion.Bottom - edgePad)
            {
                float maxFit = Math.Max(2.0f, cushionH - edgePad * 2f);
                thickness = Math.Min(thickness, Math.Min(cushionH, maxFit));
                float maxY = Math.Max(cushion.Top, cushion.Bottom - thickness);
                y = state.Edge == ResizeEdge.Top
                    ? Math.Clamp(cushion.Top + edgePad, cushion.Top, maxY)
                    : Math.Clamp(cushion.Bottom - edgePad - thickness, cushion.Top, maxY);
            }

            float leftBound = Math.Max(vr.Left + endMargin, cushion.Left + edgePad);
            float rightBound = Math.Min(vr.Right - endMargin, cushion.Right - edgePad);
            if (rightBound - leftBound < 4f * scale)
            {
                leftBound = cushion.Left + edgePad;
                rightBound = cushion.Right - edgePad;
                if (rightBound - leftBound <= 1f)
                {
                    leftBound = cushion.Left;
                    rightBound = cushion.Right;
                }
            }

            float span = Math.Max(0f, rightBound - leftBound);
            if (span <= 1f)
                return RectangleF.Empty;

            float length = Math.Min(desiredLength, span);
            float minCenter = leftBound + length * 0.5f;
            float maxCenter = rightBound - length * 0.5f;
            float centerX = minCenter <= maxCenter
                ? Math.Clamp(state.Cursor.X, minCenter, maxCenter)
                : (leftBound + rightBound) * 0.5f;

            return new RectangleF(centerX - length * 0.5f, y, length, thickness);
        }
    }

    private static void DrawEdgePill(
        Graphics g,
        ActiveHandleState state,
        RectI cushion,
        int originX,
        int originY,
        float scale,
        Color accent,
        float alpha)
    {
        RectangleF screenPill = ComputeEdgePillScreenRect(state, cushion, scale);
        var pill = new RectangleF(
            screenPill.X - originX,
            screenPill.Y - originY,
            screenPill.Width,
            screenPill.Height);

        if (pill.Width <= 1f || pill.Height <= 1f)
            return;

        // 1. Soft dark ambient shadow + subtle accent outer glow
        RectangleF outerShadowRect = RectangleF.Inflate(pill, 2.2f * scale, 2.2f * scale);
        using (var outerShadowPath = CreatePillPath(outerShadowRect))
        using (var shadowBrush = new SolidBrush(WithAlpha(Color.Black, 0.22f * alpha)))
        {
            g.FillPath(shadowBrush, outerShadowPath);
        }

        RectangleF glowRect = RectangleF.Inflate(pill, 1.1f * scale, 1.1f * scale);
        using (var glowPath = CreatePillPath(glowRect))
        using (var glowBrush = new SolidBrush(WithAlpha(accent, 0.24f * alpha)))
        {
            g.FillPath(glowBrush, glowPath);
        }

        // 2. Main Fluent accent pill with subtle luminous gradient
        using (var pillPath = CreatePillPath(pill))
        {
            Color topColor = WithAlpha(BlendWithWhite(accent, 0.20f), alpha);
            Color bottomColor = WithAlpha(Darken(accent, 0.12f), alpha);
            var gradMode = pill.Height > pill.Width
                ? LinearGradientMode.Horizontal
                : LinearGradientMode.Vertical;

            using (var fillBrush = new LinearGradientBrush(pill, topColor, bottomColor, gradMode))
            {
                g.FillPath(fillBrush, pillPath);
            }

            // 3. Dual-contrast rim: subtle dark outer edge + bright inner sheen (readable on BOTH light and dark backgrounds)
            using (var darkRim = new Pen(WithAlpha(Color.Black, 0.34f * alpha), Math.Max(1f, 1.0f * scale)))
            {
                g.DrawPath(darkRim, pillPath);
            }
        }

        RectangleF innerHighlightRect = RectangleF.Inflate(pill, -0.9f * scale, -0.9f * scale);
        if (innerHighlightRect.Width > 1.5f && innerHighlightRect.Height > 1.5f)
        {
            using var innerPath = CreatePillPath(innerHighlightRect);
            using var lightRim = new Pen(WithAlpha(Color.White, 0.55f * alpha), Math.Max(0.8f, 0.9f * scale));
            g.DrawPath(lightRim, innerPath);
        }

        // 4. Subtle frosted tactile center grip line
        using var gripPen = new Pen(WithAlpha(Color.White, 0.50f * alpha), Math.Max(1f, 1.2f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        if (pill.Height > pill.Width)
        {
            float cx = pill.X + pill.Width * 0.5f;
            float inset = pill.Height * 0.30f;
            g.DrawLine(gripPen, cx, pill.Top + inset, cx, pill.Bottom - inset);
        }
        else
        {
            float cy = pill.Y + pill.Height * 0.5f;
            float inset = pill.Width * 0.30f;
            g.DrawLine(gripPen, pill.Left + inset, cy, pill.Right - inset, cy);
        }
    }

    private static void DrawCornerBracket(
        Graphics g,
        RectI visibleRect,
        ResizeEdge corner,
        int originX,
        int originY,
        float scale,
        int armLengthDp,
        float strokeThicknessDp,
        float outwardOffsetDp,
        Color accent,
        float alpha,
        bool isAmbient,
        RectI? clipBounds = null)
    {
        float armLen = armLengthDp * scale;
        float thickness = strokeThicknessDp * scale;
        float offset = outwardOffsetDp * scale;

        float vrLeft = visibleRect.Left - originX;
        float vrTop = visibleRect.Top - originY;
        float vrRight = visibleRect.Right - originX;
        float vrBottom = visibleRect.Bottom - originY;

        float cx;
        float cy;
        switch (corner)
        {
            case ResizeEdge.TopLeft:
                cx = vrLeft - offset;
                cy = vrTop - offset;
                break;
            case ResizeEdge.TopRight:
                cx = vrRight + offset;
                cy = vrTop - offset;
                break;
            case ResizeEdge.BottomRight:
                cx = vrRight + offset;
                cy = vrBottom + offset;
                break;
            case ResizeEdge.BottomLeft:
                cx = vrLeft - offset;
                cy = vrBottom + offset;
                break;
            default:
                return;
        }

        float armLenX = armLen;
        float armLenY = armLen;

        // When constrained to clipped InteractiveBounds (e.g. corner flush with taskbar/sidebar),
        // tuck the corner vertex & arm lengths gracefully inside clipBounds so it stays crisp and draggable.
        if (clipBounds.HasValue)
        {
            RectI clip = clipBounds.Value;
            float clipLeft = clip.Left - originX;
            float clipTop = clip.Top - originY;
            float clipRight = clip.Right - originX;
            float clipBottom = clip.Bottom - originY;
            float clipW = clipRight - clipLeft;
            float clipH = clipBottom - clipTop;
            if (clipW <= 1f || clipH <= 1f)
                return;

            float maxFitThickness = Math.Max(2.0f, Math.Min(clipW, clipH) * 0.45f);
            thickness = Math.Min(thickness, maxFitThickness);

            float halfStroke = thickness * 0.5f + 1.0f * scale;
            float minX = clipLeft + halfStroke;
            float maxX = clipRight - halfStroke;
            float minY = clipTop + halfStroke;
            float maxY = clipBottom - halfStroke;

            cx = minX <= maxX ? Math.Clamp(cx, minX, maxX) : (clipLeft + clipRight) * 0.5f;
            cy = minY <= maxY ? Math.Clamp(cy, minY, maxY) : (clipTop + clipBottom) * 0.5f;

            switch (corner)
            {
                case ResizeEdge.TopLeft:
                    armLenX = Math.Min(armLen, Math.Max(2f, maxX - cx));
                    armLenY = Math.Min(armLen, Math.Max(2f, maxY - cy));
                    break;
                case ResizeEdge.TopRight:
                    armLenX = Math.Min(armLen, Math.Max(2f, cx - minX));
                    armLenY = Math.Min(armLen, Math.Max(2f, maxY - cy));
                    break;
                case ResizeEdge.BottomRight:
                    armLenX = Math.Min(armLen, Math.Max(2f, cx - minX));
                    armLenY = Math.Min(armLen, Math.Max(2f, cy - minY));
                    break;
                case ResizeEdge.BottomLeft:
                    armLenX = Math.Min(armLen, Math.Max(2f, maxX - cx));
                    armLenY = Math.Min(armLen, Math.Max(2f, cy - minY));
                    break;
            }
        }

        // Win11 rounded corner is ~8dp; concentric arc outside at +offset gives ~10-11dp radius.
        float radius = Math.Min(Math.Min(armLenX, armLenY) * 0.48f, (8.0f + outwardOffsetDp * 0.75f) * scale);

        using var path = new GraphicsPath();
        switch (corner)
        {
            case ResizeEdge.TopLeft:
                if (radius >= 1.0f)
                {
                    path.AddLine(cx, cy + armLenY, cx, cy + radius);
                    path.AddArc(cx, cy, radius * 2f, radius * 2f, 180f, 90f);
                    path.AddLine(cx + radius, cy, cx + armLenX, cy);
                }
                else
                {
                    path.AddLines([new PointF(cx, cy + armLenY), new PointF(cx, cy), new PointF(cx + armLenX, cy)]);
                }
                break;

            case ResizeEdge.TopRight:
                if (radius >= 1.0f)
                {
                    path.AddLine(cx - armLenX, cy, cx - radius, cy);
                    path.AddArc(cx - radius * 2f, cy, radius * 2f, radius * 2f, 270f, 90f);
                    path.AddLine(cx, cy + radius, cx, cy + armLenY);
                }
                else
                {
                    path.AddLines([new PointF(cx - armLenX, cy), new PointF(cx, cy), new PointF(cx, cy + armLenY)]);
                }
                break;

            case ResizeEdge.BottomRight:
                if (radius >= 1.0f)
                {
                    path.AddLine(cx, cy - armLenY, cx, cy - radius);
                    path.AddArc(cx - radius * 2f, cy - radius * 2f, radius * 2f, radius * 2f, 0f, 90f);
                    path.AddLine(cx - radius, cy, cx - armLenX, cy);
                }
                else
                {
                    path.AddLines([new PointF(cx, cy - armLenY), new PointF(cx, cy), new PointF(cx - armLenX, cy)]);
                }
                break;

            case ResizeEdge.BottomLeft:
                if (radius >= 1.0f)
                {
                    path.AddLine(cx + armLenX, cy, cx + radius, cy);
                    path.AddArc(cx, cy - radius * 2f, radius * 2f, radius * 2f, 90f, 90f);
                    path.AddLine(cx, cy - radius, cx, cy - armLenY);
                }
                else
                {
                    path.AddLines([new PointF(cx + armLenX, cy), new PointF(cx, cy), new PointF(cx, cy - armLenY)]);
                }
                break;
        }

        // 1. Soft outer shadow for depth and light-background contrast
        float shadowAlpha = isAmbient ? 0.25f * alpha : 0.24f * alpha;
        using (var shadowPen = CreateRoundPen(WithAlpha(Color.Black, shadowAlpha), thickness + 3.4f * scale))
        {
            g.DrawPath(shadowPen, path);
        }

        // 2. Crisp dark outer contrast outline
        using (var darkRimPen = CreateRoundPen(WithAlpha(Color.Black, (isAmbient ? 0.32f : 0.36f) * alpha), thickness + 1.6f * scale))
        {
            g.DrawPath(darkRimPen, path);
        }

        // 3. Subtle luminous white edge for dark-background contrast
        using (var lightHaloPen = CreateRoundPen(WithAlpha(Color.White, (isAmbient ? 0.42f : 0.52f) * alpha), thickness + 0.6f * scale))
        {
            g.DrawPath(lightHaloPen, path);
        }

        // 4. Fluent accent core stroke
        using (var corePen = CreateRoundPen(WithAlpha(accent, alpha), thickness))
        {
            g.DrawPath(corePen, path);
        }

        // 5. Inner specular highlight stroke (gives sleek Win11 glass/acrylic sheen)
        if (!isAmbient)
        {
            using var specPen = CreateRoundPen(WithAlpha(Color.White, 0.38f * alpha), Math.Max(1f, thickness * 0.32f));
            g.DrawPath(specPen, path);
        }
    }

    private static Pen CreateRoundPen(Color color, float width) => new(color, width)
    {
        StartCap = LineCap.Round,
        EndCap = LineCap.Round,
        LineJoin = LineJoin.Round
    };

    private static GraphicsPath CreatePillPath(RectangleF rect)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(rect.Width, rect.Height);
        if (diameter <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        if (rect.Height >= rect.Width)
        {
            // Vertical pill
            path.AddArc(rect.Left, rect.Top, diameter, diameter, 180f, 180f);
            path.AddArc(rect.Left, rect.Bottom - diameter, diameter, diameter, 0f, 180f);
            path.CloseFigure();
        }
        else
        {
            // Horizontal pill
            path.AddArc(rect.Left, rect.Top, diameter, diameter, 90f, 180f);
            path.AddArc(rect.Right - diameter, rect.Top, diameter, diameter, 270f, 180f);
            path.CloseFigure();
        }

        return path;
    }

    private Color ResolveAccentColor(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.CustomAccentHex)
            && TryParseHexColor(settings.CustomAccentHex, out Color custom))
        {
            return custom;
        }

        // Cache registry read for 5 seconds to keep UI rendering ultra-light
        long now = Stopwatch.GetTimestamp();
        if (_lastAccentReadTimestamp == 0 || Stopwatch.GetElapsedTime(_lastAccentReadTimestamp, now).TotalSeconds >= 5.0)
        {
            _cachedSystemAccent = ReadWindowsAccentColor();
            _lastAccentReadTimestamp = now;
        }

        return _cachedSystemAccent;
    }

    internal static Color ReadWindowsAccentColor()
    {
        try
        {
            using RegistryKey? dwmKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", writable: false);
            if (dwmKey is not null)
            {
                // AccentColor is stored as ABGR (little-endian RGBA)
                if (dwmKey.GetValue("AccentColor") is int abgr)
                {
                    int r = abgr & 0xFF;
                    int g = (abgr >> 8) & 0xFF;
                    int b = (abgr >> 16) & 0xFF;
                    return Color.FromArgb(255, r, g, b);
                }

                // ColorizationColor is stored as ARGB
                if (dwmKey.GetValue("ColorizationColor") is int argb)
                {
                    int r = (argb >> 16) & 0xFF;
                    int g = (argb >> 8) & 0xFF;
                    int b = argb & 0xFF;
                    return Color.FromArgb(255, r, g, b);
                }
            }
        }
        catch
        {
            // Ignore registry errors and fall back to Fluent blue.
        }

        return DefaultAccentColor;
    }

    internal static bool TryParseHexColor(string hex, out Color color)
    {
        string trimmed = hex.Trim();
        if (trimmed.StartsWith('#'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Length == 6 && int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            color = Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            return true;
        }

        color = DefaultAccentColor;
        return false;
    }

    internal static RectI IntersectRects(RectI a, RectI b)
    {
        if (a.IsEmpty || b.IsEmpty)
            return default;

        int left = Math.Max(a.Left, b.Left);
        int top = Math.Max(a.Top, b.Top);
        int right = Math.Min(a.Right, b.Right);
        int bottom = Math.Min(a.Bottom, b.Bottom);
        return right > left && bottom > top ? new RectI(left, top, right, bottom) : default;
    }

    private static void FillRectIfNonEmpty(Graphics g, Brush brush, RectI rect, int originX, int originY)
    {
        if (!rect.IsEmpty)
        {
            g.FillRectangle(brush, rect.Left - originX, rect.Top - originY, rect.Width, rect.Height);
        }
    }

    internal static bool IsEdgeHandle(ResizeEdge edge) =>
        edge is ResizeEdge.Left or ResizeEdge.Right or ResizeEdge.Top or ResizeEdge.Bottom;

    internal static float EaseOutCubic(float t)
    {
        float inv = 1.0f - Math.Clamp(t, 0.0f, 1.0f);
        return 1.0f - inv * inv * inv;
    }

    internal static Color WithAlpha(Color color, float alpha01)
    {
        int a = Math.Clamp((int)Math.Round(alpha01 * 255f), 0, 255);
        return Color.FromArgb(a, color.R, color.G, color.B);
    }

    internal static Color BlendWithWhite(Color color, float amount)
    {
        int r = Math.Clamp((int)Math.Round(color.R + (255 - color.R) * amount), 0, 255);
        int g = Math.Clamp((int)Math.Round(color.G + (255 - color.G) * amount), 0, 255);
        int b = Math.Clamp((int)Math.Round(color.B + (255 - color.B) * amount), 0, 255);
        return Color.FromArgb(color.A, r, g, b);
    }

    internal static Color Darken(Color color, float amount)
    {
        float factor = 1.0f - Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            color.A,
            (int)Math.Round(color.R * factor),
            (int)Math.Round(color.G * factor),
            (int)Math.Round(color.B * factor));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _fadeTimer.Stop();
        _fadeTimer.Tick -= OnFadeTimerTick;
        _fadeTimer.Dispose();

        _activeWindow.LeftButtonDown -= OnActiveWindowLeftButtonDown;
        _activeWindow.Dispose();
        _ambientWindow.Dispose();
    }
}
