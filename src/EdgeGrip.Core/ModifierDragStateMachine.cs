namespace EdgeGrip.Core;

public enum DragActionKind
{
    None,
    Resize,
    Move
}

public enum ModifierButton
{
    Left,
    Right,
    XButton1,
    XButton2
}

public readonly record struct ModifierEventResult(
    bool ConsumeEvent,
    bool StartDrag,
    DragActionKind ActionKind,
    WindowSnapshot? TargetWindow,
    ResizeEdge Edge,
    bool ReplayClick,
    ModifierButton ReplayButton,
    PointI ReplayPoint,
    bool SuppressAltMenu
);

public sealed class ModifierDragStateMachine
{
    public const int KeyboardDragThresholdDp = 4;
    public const int SideButtonDragThresholdDp = 6;

    private enum InternalState
    {
        Idle,
        Pending,
        Dragging
    }

    private InternalState _state = InternalState.Idle;
    private ModifierButton _activeButton;
    private DragActionKind _actionKind = DragActionKind.None;
    private WindowSnapshot? _targetWindow;
    private ResizeEdge _edge = ResizeEdge.None;
    private PointI _downPoint;
    private int _thresholdDp = KeyboardDragThresholdDp;
    private bool _usesAlt;

    // Tracks one-handed XButton1/XButton2 hold for combo "XButton + Left" move.
    private bool _xButtonHeld;
    private ModifierButton _heldXButton;
    private bool _xButtonUsedForCombo;

    public static ResizeEdge ResolveGridEdge(RectI visibleRect, PointI cursor)
    {
        if (visibleRect.IsEmpty)
        {
            return ResizeEdge.None;
        }

        double relX = (cursor.X - visibleRect.Left) / (double)visibleRect.Width;
        double relY = (cursor.Y - visibleRect.Top) / (double)visibleRect.Height;

        int col = relX < (1.0 / 3.0) ? 0 : (relX < (2.0 / 3.0) ? 1 : 2);
        int row = relY < (1.0 / 3.0) ? 0 : (relY < (2.0 / 3.0) ? 1 : 2);

        return (row, col) switch
        {
            (0, 0) => ResizeEdge.TopLeft,
            (0, 1) => ResizeEdge.Top,
            (0, 2) => ResizeEdge.TopRight,
            (1, 0) => ResizeEdge.Left,
            (1, 2) => ResizeEdge.Right,
            (2, 0) => ResizeEdge.BottomLeft,
            (2, 1) => ResizeEdge.Bottom,
            (2, 2) => ResizeEdge.BottomRight,
            _ => ResolveNearestCorner(visibleRect, cursor)
        };
    }

    public ModifierEventResult OnButtonDown(
        ModifierButton button,
        PointI cursor,
        bool modifierActive,
        IReadOnlyList<WindowSnapshot> snapshots,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.Enabled || !settings.SupportsModifierShortcuts)
        {
            return PassThrough(button, cursor);
        }

        bool isSideButtonTrigger = settings.ModifierKey is ModifierTrigger.XButton1 or ModifierTrigger.XButton2;
        if (isSideButtonTrigger)
        {
            return HandleSideButtonModeDown(button, cursor, modifierActive, snapshots, settings);
        }

        return HandleKeyboardModeDown(button, cursor, modifierActive, snapshots, settings);
    }

    public ModifierEventResult OnPointerMove(PointI cursor, int dpi, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (_state != InternalState.Pending || _actionKind == DragActionKind.None || _targetWindow is null)
        {
            return default;
        }

        int dx = cursor.X - _downPoint.X;
        int dy = cursor.Y - _downPoint.Y;
        double distPx = Math.Sqrt((double)dx * dx + (double)dy * dy);
        int thresholdPx = HitZoneGeometry.ScaleDp(_thresholdDp, dpi);

        if (distPx < thresholdPx)
        {
            return default;
        }

        _state = InternalState.Dragging;
        return new ModifierEventResult(
            ConsumeEvent: false,
            StartDrag: true,
            ActionKind: _actionKind,
            TargetWindow: _targetWindow,
            Edge: _edge,
            ReplayClick: false,
            ReplayButton: _activeButton,
            ReplayPoint: _downPoint,
            SuppressAltMenu: _usesAlt);
    }

    public ModifierEventResult OnButtonUp(ModifierButton button, PointI cursor)
    {
        // Handle release of the held side-button after a combo move (XButton + Left) already consumed it.
        if (_xButtonHeld && button == _heldXButton)
        {
            bool hadCombo = _xButtonUsedForCombo;
            _xButtonHeld = false;
            _xButtonUsedForCombo = false;

            if (hadCombo && (_state == InternalState.Idle || _activeButton != button))
            {
                // Side button was used as a modifier for Left-drag move; consume release without replaying side-button click.
                return new ModifierEventResult(
                    ConsumeEvent: true,
                    StartDrag: false,
                    ActionKind: DragActionKind.None,
                    TargetWindow: null,
                    Edge: ResizeEdge.None,
                    ReplayClick: false,
                    ReplayButton: button,
                    ReplayPoint: cursor,
                    SuppressAltMenu: false);
            }
        }

        if (_state == InternalState.Idle || button != _activeButton)
        {
            return PassThrough(button, cursor);
        }

        if (_state == InternalState.Pending)
        {
            ModifierButton replayBtn = _activeButton;
            PointI replayPoint = _downPoint;
            ClearActiveOperation();

            return new ModifierEventResult(
                ConsumeEvent: true,
                StartDrag: false,
                ActionKind: DragActionKind.None,
                TargetWindow: null,
                Edge: ResizeEdge.None,
                ReplayClick: true,
                ReplayButton: replayBtn,
                ReplayPoint: replayPoint,
                SuppressAltMenu: false);
        }

        // _state == InternalState.Dragging
        bool suppressAlt = _usesAlt;
        ClearActiveOperation();

        return new ModifierEventResult(
            ConsumeEvent: true,
            StartDrag: false,
            ActionKind: DragActionKind.None,
            TargetWindow: null,
            Edge: ResizeEdge.None,
            ReplayClick: false,
            ReplayButton: button,
            ReplayPoint: cursor,
            SuppressAltMenu: suppressAlt);
    }

    public void Reset()
    {
        ClearActiveOperation();
        _xButtonHeld = false;
        _xButtonUsedForCombo = false;
    }

    private ModifierEventResult HandleKeyboardModeDown(
        ModifierButton button,
        PointI cursor,
        bool modifierActive,
        IReadOnlyList<WindowSnapshot> snapshots,
        AppSettings settings)
    {
        if (!modifierActive || _state != InternalState.Idle)
        {
            return PassThrough(button, cursor);
        }

        DragActionKind kind = button switch
        {
            ModifierButton.Right when settings.ModifierResizeEnabled => DragActionKind.Resize,
            ModifierButton.Left when settings.ModifierMoveEnabled => DragActionKind.Move,
            _ => DragActionKind.None
        };

        if (kind == DragActionKind.None)
        {
            return PassThrough(button, cursor);
        }

        WindowSnapshot? target = HitZoneGeometry.FindEligibleWindowAtPoint(snapshots, cursor);
        if (target is null)
        {
            return PassThrough(button, cursor);
        }

        ResizeEdge edge = kind == DragActionKind.Resize
            ? ResolveGridEdge(target.VisibleRect, cursor)
            : ResizeEdge.None;

        _state = InternalState.Pending;
        _activeButton = button;
        _actionKind = kind;
        _targetWindow = target;
        _edge = edge;
        _downPoint = cursor;
        _thresholdDp = KeyboardDragThresholdDp;
        _usesAlt = settings.ModifierKey is ModifierTrigger.Alt or ModifierTrigger.CtrlAlt;

        return new ModifierEventResult(
            ConsumeEvent: true,
            StartDrag: false,
            ActionKind: DragActionKind.None,
            TargetWindow: target,
            Edge: edge,
            ReplayClick: false,
            ReplayButton: button,
            ReplayPoint: cursor,
            SuppressAltMenu: false);
    }

    private ModifierEventResult HandleSideButtonModeDown(
        ModifierButton button,
        PointI cursor,
        bool modifierActive,
        IReadOnlyList<WindowSnapshot> snapshots,
        AppSettings settings)
    {
        ModifierButton triggerButton = settings.ModifierKey == ModifierTrigger.XButton1
            ? ModifierButton.XButton1
            : ModifierButton.XButton2;

        // Direct press of the configured side button: pending 6dp resize (or combo anchor for Left move).
        if (button == triggerButton)
        {
            if (!settings.ModifierResizeEnabled && !settings.ModifierMoveEnabled)
            {
                return PassThrough(button, cursor);
            }

            if (_state != InternalState.Idle)
            {
                return PassThrough(button, cursor);
            }

            WindowSnapshot? target = HitZoneGeometry.FindEligibleWindowAtPoint(snapshots, cursor);
            if (target is null)
            {
                return PassThrough(button, cursor);
            }

            DragActionKind kind = settings.ModifierResizeEnabled
                ? DragActionKind.Resize
                : DragActionKind.None;
            ResizeEdge edge = kind == DragActionKind.Resize
                ? ResolveGridEdge(target.VisibleRect, cursor)
                : ResizeEdge.None;

            _xButtonHeld = true;
            _heldXButton = triggerButton;
            _xButtonUsedForCombo = false;

            _state = InternalState.Pending;
            _activeButton = triggerButton;
            _actionKind = kind;
            _targetWindow = target;
            _edge = edge;
            _downPoint = cursor;
            _thresholdDp = SideButtonDragThresholdDp;
            _usesAlt = false;

            return new ModifierEventResult(
                ConsumeEvent: true,
                StartDrag: false,
                ActionKind: DragActionKind.None,
                TargetWindow: target,
                Edge: edge,
                ReplayClick: false,
                ReplayButton: button,
                ReplayPoint: cursor,
                SuppressAltMenu: false);
        }

        // Side button held + Left button down -> one-handed window move!
        if (button == ModifierButton.Left &&
            settings.ModifierMoveEnabled &&
            ((_state == InternalState.Pending && _xButtonHeld) || modifierActive))
        {
            if (_state == InternalState.Dragging)
            {
                return PassThrough(button, cursor);
            }

            WindowSnapshot? target = HitZoneGeometry.FindEligibleWindowAtPoint(snapshots, cursor) ?? _targetWindow;
            if (target is null)
            {
                return PassThrough(button, cursor);
            }

            if (_xButtonHeld)
            {
                _xButtonUsedForCombo = true;
            }

            _state = InternalState.Pending;
            _activeButton = ModifierButton.Left;
            _actionKind = DragActionKind.Move;
            _targetWindow = target;
            _edge = ResizeEdge.None;
            _downPoint = cursor;
            _thresholdDp = KeyboardDragThresholdDp;
            _usesAlt = false;

            return new ModifierEventResult(
                ConsumeEvent: true,
                StartDrag: false,
                ActionKind: DragActionKind.None,
                TargetWindow: target,
                Edge: ResizeEdge.None,
                ReplayClick: false,
                ReplayButton: button,
                ReplayPoint: cursor,
                SuppressAltMenu: false);
        }

        return PassThrough(button, cursor);
    }

    private void ClearActiveOperation()
    {
        _state = InternalState.Idle;
        _actionKind = DragActionKind.None;
        _targetWindow = null;
        _edge = ResizeEdge.None;
        _downPoint = default;
        _thresholdDp = KeyboardDragThresholdDp;
        _usesAlt = false;
    }

    private static ResizeEdge ResolveNearestCorner(RectI r, PointI p)
    {
        int dxLeft = p.X - r.Left;
        int dxRight = r.Right - p.X;
        int dyTop = p.Y - r.Top;
        int dyBottom = r.Bottom - p.Y;

        bool closerLeft = dxLeft < dxRight;
        bool closerTop = dyTop < dyBottom;

        return (closerTop, closerLeft) switch
        {
            (true, true) => ResizeEdge.TopLeft,
            (true, false) => ResizeEdge.TopRight,
            (false, true) => ResizeEdge.BottomLeft,
            (false, false) => ResizeEdge.BottomRight
        };
    }

    private static ModifierEventResult PassThrough(ModifierButton button, PointI cursor) =>
        new(
            ConsumeEvent: false,
            StartDrag: false,
            ActionKind: DragActionKind.None,
            TargetWindow: null,
            Edge: ResizeEdge.None,
            ReplayClick: false,
            ReplayButton: button,
            ReplayPoint: cursor,
            SuppressAltMenu: false);
}
