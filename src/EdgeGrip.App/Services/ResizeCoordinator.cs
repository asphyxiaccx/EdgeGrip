using System.Runtime.InteropServices;
using System.Windows.Forms;
using EdgeGrip.App.Native;
using EdgeGrip.Core;

namespace EdgeGrip.App.Services;

public sealed class ResizeCoordinator : IDisposable
{
    private const uint WM_APP_SNAPSHOTS_UPDATED = Win32Native.WM_APP + 101;
    private const uint WM_APP_RENDER_OVERLAY = Win32Native.WM_APP + 102;
    private const uint WM_APP_PROCESS_DRAG = Win32Native.WM_APP + 103;
    private const long DragCoalesceIntervalMs = 8; // ~120 Hz

    private enum DragMode
    {
        None = 0,
        Border = 1,
        Modifier = 2
    }

    private enum DragOpKind
    {
        Begin = 0,
        Move = 1,
        Finish = 2,
        Restore = 3
    }

    private readonly record struct PendingDragOp(
        DragOpKind Kind,
        ResizeSession? Session,
        nint Hwnd,
        RectI RestoreRect,
        PointI Cursor,
        bool ActivateWindow,
        int Dpi,
        bool IsModifierDrag);

    private readonly IOverlayHost _overlayHost;
    private readonly WindowTracker _windowTracker;
    private readonly InputHookService _inputHooks;
    private readonly HysteresisController _hysteresis = new();
    private readonly EdgeBrakeFilter _edgeBrake = new();
    private readonly ModifierDragStateMachine _modifierMachine = new();
    private readonly System.Windows.Forms.Timer _maintenanceTimer;
    private readonly MessageRelayWindow _messageWindow;
    private readonly List<PendingDragOp> _pendingDragOps = new(4);

    private AppSettings _settings;
    private bool _started;
    private bool _isPaused;
    private int _disposed;
    private int _snapshotDispatchPending;
    private int _overlayDispatchPending;
    private int _dragDispatchPending;

    private bool _hasPendingOverlayState;
    private ActiveHandleState _pendingOverlayState;

    private DragMode _dragMode;
    private ResizeSession? _activeSession;
    private int _activeDragDpi = 96;
    private long _lastDragApplyMs;
    private PendingDragOp? _throttledMoveOp;
    private PointI _lastPointerCursor;

    private bool _modifierTrackingActive;
    private ModifierButton? _activeModifierButton;
    private ModifierButton? _heldSideButtonForCombo;
    private WindowSnapshot? _pendingModifierTarget;
    private bool _menuMaskSentForCurrentDrag;
    private bool _xButton1Down;
    private bool _xButton2Down;
    private int _swallowedDownButtonsMask;
    private int _suppressNextUpMask;

    public event Action<bool>? PausedChanged;

    public ResizeCoordinator(AppSettings settings, IOverlayHost overlayHost)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _overlayHost = overlayHost ?? throw new ArgumentNullException(nameof(overlayHost));

        _settings = settings.Clone();
        _settings.Clamp();
        _isPaused = !_settings.Enabled;

        _windowTracker = new WindowTracker(_settings);
        _windowTracker.SnapshotsUpdated += OnTrackerSnapshotsUpdated;

        _inputHooks = new InputHookService(new HookSink(this));
        _overlayHost.ActiveHandleLeftButtonDown += OnOverlayActiveLeftButtonDown;

        _messageWindow = new MessageRelayWindow(this);
        _maintenanceTimer = new System.Windows.Forms.Timer
        {
            Interval = 8
        };
        _maintenanceTimer.Tick += OnMaintenanceTimerTick;
    }

    public AppSettings CurrentSettings => _settings.Clone();

    public bool IsPaused => _isPaused;

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0 || _started)
            return;

        _started = true;
        _messageWindow.EnsureCreated();
        _windowTracker.Start();
        _inputHooks.Install();

        if (!_isPaused && _settings.Enabled)
        {
            UpdateAmbientFromSnapshots(_windowTracker.GetSnapshot());
        }
        else
        {
            HideAllOverlaysClean();
        }
    }

    public void UpdateSettings(AppSettings newSettings)
    {
        ArgumentNullException.ThrowIfNull(newSettings);
        if (Volatile.Read(ref _disposed) != 0)
            return;

        bool prevEnabled = _settings.Enabled;
        AppSettings cloned = newSettings.Clone();
        cloned.Clamp();
        _settings = cloned;

        _windowTracker.UpdateSettings(cloned);

        if (cloned.Enabled != prevEnabled)
        {
            SetPaused(!cloned.Enabled);
        }

        if (!_started)
            return;

        if (_isPaused || !_settings.Enabled)
        {
            HideAllOverlaysClean();
            return;
        }

        UpdateAmbientFromSnapshots(_windowTracker.GetSnapshot());

        if (_dragMode == DragMode.None &&
            _hysteresis.State is HysteresisState.Engaged or HysteresisState.Grace)
        {
            long nowMs = InputHookService.GetMonotonicMs();
            HysteresisUpdate update = _hysteresis.UpdatePointer(_windowTracker.GetSnapshot(), _lastPointerCursor, nowMs, _settings);
            SyncHoverOverlay(update, immediateHideOnly: false);
        }
    }

    public void SetPaused(bool paused)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (_isPaused == paused)
            return;

        _isPaused = paused;

        if (paused)
        {
            AbortDragAndResetState(restoreOriginalWindowRect: false);
            HideAllOverlaysClean();
        }
        else if (_started && _settings.Enabled)
        {
            _windowTracker.RequestRefresh();
            UpdateAmbientFromSnapshots(_windowTracker.GetSnapshot());
        }

        PausedChanged?.Invoke(paused);
    }

    public void TogglePaused()
    {
        SetPaused(!_isPaused);
    }

    internal string? LastSkipped => _windowTracker.LastSkipped;

    public string? GetCurrentForegroundProcessName() =>
        _windowTracker.GetForegroundProcessName();

    private void OnTrackerSnapshotsUpdated()
    {
        if (Volatile.Read(ref _disposed) != 0 || !_started)
            return;

        nint msgHwnd = _messageWindow.Handle;
        if (msgHwnd == nint.Zero)
            return;

        if (Interlocked.Exchange(ref _snapshotDispatchPending, 1) == 0)
        {
            Win32Native.PostMessage(msgHwnd, WM_APP_SNAPSHOTS_UPDATED, nuint.Zero, nint.Zero);
        }
    }

    private void HandleSnapshotsUpdatedOnUiThread()
    {
        Interlocked.Exchange(ref _snapshotDispatchPending, 0);

        if (Volatile.Read(ref _disposed) != 0 || !_started)
            return;

        if (_isPaused || !_settings.Enabled)
        {
            HideAllOverlaysClean();
            return;
        }

        WindowSnapshot[] snapshots = _windowTracker.GetSnapshot();
        UpdateAmbientFromSnapshots(snapshots);

        if (_dragMode == DragMode.None &&
            _hysteresis.State is HysteresisState.Engaged or HysteresisState.Grace)
        {
            PointI cursor = _lastPointerCursor;
            if (Win32Native.GetCursorPos(out Win32Native.POINT pt))
            {
                cursor = new PointI(pt.X, pt.Y);
                _lastPointerCursor = cursor;
            }

            long nowMs = InputHookService.GetMonotonicMs();
            HysteresisUpdate update = _hysteresis.UpdatePointer(snapshots, cursor, nowMs, _settings);
            SyncHoverOverlay(update, immediateHideOnly: false);
            EnsureMaintenanceTimerState();
        }
    }

    private void HandleRenderOverlayOnUiThread()
    {
        Interlocked.Exchange(ref _overlayDispatchPending, 0);

        if (Volatile.Read(ref _disposed) != 0 || !_started || _isPaused || !_settings.Enabled)
            return;

        if (!_hasPendingOverlayState)
            return;

        _overlayHost.UpdateActiveHandle(_pendingOverlayState, _settings);
    }

    private void HandleProcessDragOnUiThread()
    {
        Interlocked.Exchange(ref _dragDispatchPending, 0);

        if (Volatile.Read(ref _disposed) != 0)
        {
            _pendingDragOps.Clear();
            _throttledMoveOp = null;
            return;
        }

        while (_pendingDragOps.Count > 0)
        {
            PendingDragOp op = _pendingDragOps[0];
            _pendingDragOps.RemoveAt(0);

            switch (op.Kind)
            {
                case DragOpKind.Begin:
                    if (op.ActivateWindow && Win32Native.IsWindow(op.Hwnd))
                    {
                        ActivateWindowIfNeeded(op.Hwnd);
                        _windowTracker.RequestRefresh();
                    }
                    break;

                case DragOpKind.Move:
                {
                    if (_dragMode == DragMode.None || !ReferenceEquals(_activeSession, op.Session))
                        break;

                    long nowMs = InputHookService.GetMonotonicMs();
                    if (nowMs - _lastDragApplyMs < DragCoalesceIntervalMs)
                    {
                        _throttledMoveOp = op;
                    }
                    else
                    {
                        _throttledMoveOp = null;
                        ExecuteDragStepOnUiThread(op.Session!, op.Cursor, op.Dpi, op.IsModifierDrag, nowMs, isFinalFinish: false);
                    }
                    break;
                }

                case DragOpKind.Finish:
                    _throttledMoveOp = null;
                    if (op.Session is not null)
                    {
                        ExecuteDragStepOnUiThread(
                            op.Session,
                            op.Cursor,
                            op.Dpi,
                            op.IsModifierDrag,
                            InputHookService.GetMonotonicMs(),
                            isFinalFinish: true);
                        _windowTracker.RequestRefresh();
                    }
                    break;

                case DragOpKind.Restore:
                    _throttledMoveOp = null;
                    if (op.Hwnd != nint.Zero && Win32Native.IsWindow(op.Hwnd))
                    {
                        Win32Native.SetWindowPos(
                            op.Hwnd,
                            nint.Zero,
                            op.RestoreRect.Left,
                            op.RestoreRect.Top,
                            op.RestoreRect.Width,
                            op.RestoreRect.Height,
                            Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE);
                        _windowTracker.RequestRefresh();
                    }
                    break;
            }
        }

        EnsureMaintenanceTimerState();
    }

    private void UpdateAmbientFromSnapshots(WindowSnapshot[] snapshots)
    {
        if (_isPaused || !_settings.Enabled || _settings.DisplayMode != HandleDisplayMode.PersistentCorners)
        {
            _overlayHost.UpdateAmbientTarget(null, _settings);
            return;
        }

        WindowSnapshot? foregroundEligible = null;
        for (int i = 0; i < snapshots.Length; i++)
        {
            WindowSnapshot s = snapshots[i];
            if (s.IsForeground && s.IsEligible)
            {
                foregroundEligible = s;
                break;
            }
        }

        _overlayHost.UpdateAmbientTarget(foregroundEligible, _settings);
    }

    private void OnOverlayActiveLeftButtonDown(PointI cursor)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_started || _isPaused || !_settings.Enabled)
            return;

        if (_dragMode != DragMode.None || _modifierTrackingActive)
            return;

        TryBeginBorderDrag(cursor, InputHookService.GetMonotonicMs());
    }

    private BrakeResult HandleHookMouseMove(PointI rawCursor, long timestampMs)
    {
        _lastPointerCursor = rawCursor;

        if (_isPaused || !_settings.Enabled)
            return new BrakeResult(false, rawCursor);

        if (_dragMode != DragMode.None && _activeSession is not null)
        {
            EnqueueMoveOp(_activeSession, rawCursor, _activeDragDpi, _dragMode == DragMode.Modifier);
            return new BrakeResult(false, rawCursor);
        }

        if (_modifierTrackingActive)
        {
            int pendingDpi = _pendingModifierTarget?.Dpi ?? 96;
            ModifierEventResult moveResult = _modifierMachine.OnPointerMove(rawCursor, pendingDpi, _settings);
            if (moveResult.StartDrag && moveResult.TargetWindow is not null && moveResult.ActionKind != DragActionKind.None)
            {
                BeginModifierDrag(moveResult, rawCursor);
            }

            return new BrakeResult(false, rawCursor);
        }

        WindowSnapshot[] snapshots = _windowTracker.GetSnapshot();
        HitTestResult hit = HitZoneGeometry.HitTestSnapshots(snapshots, rawCursor, _settings);
        int dpi = hit.Window?.Dpi ?? 96;

        BrakeResult brake = _edgeBrake.FilterMove(rawCursor, hit.IsInEnterZone, isDragging: false, dpi, timestampMs, _settings);
        PointI effectiveCursor = brake.Applied ? brake.AdjustedCursor : rawCursor;
        _lastPointerCursor = effectiveCursor;

        HysteresisUpdate update = _hysteresis.UpdatePointer(snapshots, effectiveCursor, timestampMs, _settings);
        SyncHoverOverlay(update, immediateHideOnly: false);
        EnsureMaintenanceTimerState();

        return brake;
    }

    private bool HandleHookMouseButtonDown(ModifierButton button, PointI cursor, long timestampMs)
    {
        _lastPointerCursor = cursor;

        if (button == ModifierButton.XButton1)
            _xButton1Down = true;
        else if (button == ModifierButton.XButton2)
            _xButton2Down = true;

        if (_isPaused || !_settings.Enabled)
            return false;

        if (_dragMode != DragMode.None)
            return false;

        bool isSideTriggerButton =
            (_settings.ModifierKey == ModifierTrigger.XButton1 && button == ModifierButton.XButton1) ||
            (_settings.ModifierKey == ModifierTrigger.XButton2 && button == ModifierButton.XButton2);

        bool triggerActive = IsModifierTriggerActiveForButtonDown(button);
        bool triggerAllowed = button == ModifierButton.Left
            ? _settings.ModifierMoveEnabled
            : isSideTriggerButton
                ? (_settings.ModifierResizeEnabled || _settings.ModifierMoveEnabled)
                : _settings.ModifierResizeEnabled;

        if (_settings.SupportsModifierShortcuts && triggerActive && triggerAllowed)
        {
            WindowSnapshot[] snapshots = _windowTracker.GetSnapshot();
            ModifierEventResult res = _modifierMachine.OnButtonDown(button, cursor, modifierActive: true, snapshots, _settings);
            if (res.ConsumeEvent)
            {
                _modifierTrackingActive = true;
                _activeModifierButton = button;
                if (isSideTriggerButton)
                {
                    _heldSideButtonForCombo = button;
                }
                _pendingModifierTarget = res.TargetWindow;
                _menuMaskSentForCurrentDrag = false;
                _swallowedDownButtonsMask |= 1 << (int)button;

                HideActiveOverlayImmediate();
                _hysteresis.CancelToIdle();
                _edgeBrake.Reset();
                EnsureMaintenanceTimerState();
                return true;
            }
        }

        if (button == ModifierButton.Left && TryBeginBorderDrag(cursor, timestampMs))
        {
            _swallowedDownButtonsMask |= 1 << (int)button;
            return true;
        }

        if (button is ModifierButton.Right or ModifierButton.XButton1 or ModifierButton.XButton2)
        {
            CancelHoverForPassThrough();
        }

        return false;
    }

    private bool HandleHookMouseButtonUp(ModifierButton button, PointI cursor, long timestampMs)
    {
        _lastPointerCursor = cursor;

        if (button == ModifierButton.XButton1)
            _xButton1Down = false;
        else if (button == ModifierButton.XButton2)
            _xButton2Down = false;

        int bit = 1 << (int)button;
        _swallowedDownButtonsMask &= ~bit;

        if ((_suppressNextUpMask & bit) != 0)
        {
            _suppressNextUpMask &= ~bit;
            return true;
        }

        if (_dragMode == DragMode.Border && button == ModifierButton.Left)
        {
            FinishBorderDrag(cursor, timestampMs);
            return true;
        }

        if (_modifierTrackingActive || _dragMode == DragMode.Modifier || _heldSideButtonForCombo == button)
        {
            ModifierEventResult res = _modifierMachine.OnButtonUp(button, cursor);
            if (_heldSideButtonForCombo == button)
            {
                _heldSideButtonForCombo = null;
            }

            if (_dragMode == DragMode.Modifier)
            {
                if (_activeModifierButton == button && res.ConsumeEvent)
                {
                    FinishModifierDrag(cursor);

                    if (res.SuppressAltMenu && !_menuMaskSentForCurrentDrag)
                    {
                        InputHookService.SendMenuSuppressionDummyKey();
                    }

                    _menuMaskSentForCurrentDrag = false;
                    _modifierTrackingActive = false;
                    _activeModifierButton = null;
                    _pendingModifierTarget = null;
                    return true;
                }

                // Combo side-button released while Left move drag continues.
                return res.ConsumeEvent;
            }

            if (res.ConsumeEvent)
            {
                if (res.ReplayClick)
                {
                    InputHookService.SendClickReplay(res.ReplayButton, res.ReplayPoint);
                }

                if (res.SuppressAltMenu && !_menuMaskSentForCurrentDrag)
                {
                    InputHookService.SendMenuSuppressionDummyKey();
                }

                if (_activeModifierButton == button)
                {
                    _menuMaskSentForCurrentDrag = false;
                    _modifierTrackingActive = false;
                    _activeModifierButton = null;
                    _pendingModifierTarget = null;
                }
                return true;
            }
        }

        return false;
    }

    private void HandleHookMiddleButtonDown(PointI cursor, long timestampMs)
    {
        _lastPointerCursor = cursor;
        if (_dragMode == DragMode.None)
        {
            CancelHoverForPassThrough();
        }
    }

    private void HandleHookMouseWheel(PointI cursor, long timestampMs)
    {
        _lastPointerCursor = cursor;
        if (_dragMode != DragMode.None || _modifierTrackingActive)
            return;

        if (_hysteresis.State is HysteresisState.Engaged or HysteresisState.Grace)
        {
            HideActiveOverlayImmediate();
            _hysteresis.EnterCooldown(timestampMs, 250);
            _edgeBrake.Reset();
            EnsureMaintenanceTimerState();
        }
    }

    private bool HandleHookEscapePressed(long timestampMs)
    {
        if (_dragMode != DragMode.None && _activeSession is not null)
        {
            AbortDragAndResetState(restoreOriginalWindowRect: true);
            return true;
        }

        if (_modifierTrackingActive)
        {
            SuppressPendingSwallowedButtonsOnCancel();
            _modifierMachine.Reset();
            _modifierTrackingActive = false;
            _activeModifierButton = null;
            _heldSideButtonForCombo = null;
            _pendingModifierTarget = null;
            _menuMaskSentForCurrentDrag = false;
        }

        return false;
    }

    private bool HandleHookPauseHotkeyPressed()
    {
        TogglePaused();
        return true;
    }

    private bool IsModifierTriggerActiveForButtonDown(ModifierButton button)
    {
        return _settings.ModifierKey switch
        {
            ModifierTrigger.Alt or ModifierTrigger.Win or ModifierTrigger.CtrlAlt =>
                button is ModifierButton.Left or ModifierButton.Right &&
                InputHookService.IsKeyboardModifierActive(_settings.ModifierKey),

            ModifierTrigger.XButton1 =>
                button == ModifierButton.XButton1 ||
                (button == ModifierButton.Left && _xButton1Down),

            ModifierTrigger.XButton2 =>
                button == ModifierButton.XButton2 ||
                (button == ModifierButton.Left && _xButton2Down),

            _ => false
        };
    }

    private bool TryBeginBorderDrag(PointI cursor, long timestampMs)
    {
        if (_dragMode != DragMode.None)
            return false;

        if (!_hysteresis.CanStartBorderDrag(cursor, timestampMs))
            return false;

        nint hwnd = _hysteresis.ActiveHwnd;
        ResizeEdge edge = _hysteresis.ActiveEdge;
        int dpi = _hysteresis.ActiveDpi > 0 ? _hysteresis.ActiveDpi : 96;

        if (hwnd == nint.Zero || edge == ResizeEdge.None)
            return false;

        WindowSnapshot[] snapshots = _windowTracker.GetSnapshot();
        if (HitZoneGeometry.IsPointOccludedForWindow(snapshots, hwnd, cursor) ||
            HitZoneGeometry.IsEdgeOccluded(snapshots, hwnd, edge, cursor))
        {
            CancelHoverForPassThrough();
            return false;
        }

        WindowSnapshot? snap = FindSnapshotByHwnd(snapshots, hwnd);
        RectI visibleRect = snap is not null && !snap.VisibleRect.IsEmpty ? snap.VisibleRect : _hysteresis.ActiveVisibleRect;
        RectI windowRect = snap is not null && !snap.WindowRect.IsEmpty ? snap.WindowRect : visibleRect;
        if (visibleRect.IsEmpty || windowRect.IsEmpty)
            return false;

        _activeSession = new ResizeSession(hwnd, edge, visibleRect, windowRect, cursor, dpi, isMove: false);
        _activeDragDpi = dpi;
        _dragMode = DragMode.Border;
        _lastDragApplyMs = timestampMs - DragCoalesceIntervalMs; // Allow immediate first step off-hook
        _throttledMoveOp = null;

        _hysteresis.EnterDragging();
        _edgeBrake.Reset();

        // Queue foreground activation & initial drag handle render off the hook!
        EnqueueBeginOp(hwnd, activateWindow: snap is null || !snap.IsForeground);
        PostActiveOverlayForDrag(visibleRect, cursor, isOccluded: false);
        EnsureMaintenanceTimerState();
        return true;
    }

    private void BeginModifierDrag(ModifierEventResult res, PointI currentCursor)
    {
        WindowSnapshot target = res.TargetWindow!;
        nint hwnd = target.Hwnd;
        RectI visibleRect = target.VisibleRect;
        RectI windowRect = target.WindowRect;

        if (hwnd == nint.Zero || visibleRect.IsEmpty || windowRect.IsEmpty)
        {
            _modifierMachine.Reset();
            _modifierTrackingActive = false;
            _activeModifierButton = null;
            _pendingModifierTarget = null;
            return;
        }

        if (_settings.ModifierKey is ModifierTrigger.Alt or ModifierTrigger.Win or ModifierTrigger.CtrlAlt)
        {
            InputHookService.SendMenuSuppressionDummyKey();
            _menuMaskSentForCurrentDrag = true;
        }

        bool isMove = res.ActionKind == DragActionKind.Move;
        ResizeEdge edge = isMove ? ResizeEdge.None : res.Edge;
        int dpi = target.Dpi > 0 ? target.Dpi : 96;

        _activeSession = new ResizeSession(hwnd, edge, visibleRect, windowRect, currentCursor, dpi, isMove);
        _activeDragDpi = dpi;
        _dragMode = DragMode.Modifier;
        _lastDragApplyMs = InputHookService.GetMonotonicMs() - DragCoalesceIntervalMs;
        _throttledMoveOp = null;

        if (_settings.RaiseWindowOnModifierDrag && !target.IsForeground)
        {
            EnqueueBeginOp(hwnd, activateWindow: true);
        }

        if (isMove)
        {
            HideActiveOverlayImmediate();
        }
        else
        {
            bool occluded = !_settings.RaiseWindowOnModifierDrag &&
                            HitZoneGeometry.IsEdgeOccluded(_windowTracker.GetSnapshot(), hwnd, edge, currentCursor);
            PostActiveOverlayForDrag(visibleRect, currentCursor, occluded);
        }

        EnqueueMoveOp(_activeSession, currentCursor, dpi, isModifierDrag: true);
        EnsureMaintenanceTimerState();
    }

    private void FinishBorderDrag(PointI cursor, long timestampMs)
    {
        ResizeSession? finished = _activeSession;
        int dpi = _activeDragDpi;

        _activeSession = null;
        _dragMode = DragMode.None;
        _throttledMoveOp = null;
        _edgeBrake.Reset();

        _hysteresis.ExitDragging(timestampMs);
        HideActiveOverlayImmediate();

        if (finished is not null)
        {
            EnqueueFinishOp(finished, cursor, dpi, isModifierDrag: false);
        }

        EnsureMaintenanceTimerState();
    }

    private void FinishModifierDrag(PointI cursor)
    {
        ResizeSession? finished = _activeSession;
        int dpi = _activeDragDpi;

        _activeSession = null;
        _dragMode = DragMode.None;
        _throttledMoveOp = null;
        _edgeBrake.Reset();

        _hysteresis.CancelToIdle();
        HideActiveOverlayImmediate();

        if (finished is not null)
        {
            EnqueueFinishOp(finished, cursor, dpi, isModifierDrag: true);
        }

        EnsureMaintenanceTimerState();
    }

    private void AbortDragAndResetState(bool restoreOriginalWindowRect)
    {
        ResizeSession? session = _activeSession;
        _activeSession = null;
        _dragMode = DragMode.None;
        _throttledMoveOp = null;

        SuppressPendingSwallowedButtonsOnCancel();

        if (restoreOriginalWindowRect && session is not null && session.Hwnd != nint.Zero)
        {
            EnqueueRestoreOp(session.Hwnd, session.StartWindowRect);
        }
        else
        {
            _pendingDragOps.Clear();
        }

        _modifierMachine.Reset();
        _modifierTrackingActive = false;
        _activeModifierButton = null;
        _heldSideButtonForCombo = null;
        _pendingModifierTarget = null;
        _menuMaskSentForCurrentDrag = false;
        _edgeBrake.Reset();
        _hysteresis.CancelToIdle();
        HideActiveOverlayImmediate();
        EnsureMaintenanceTimerState();
    }

    private void SuppressPendingSwallowedButtonsOnCancel()
    {
        if (_swallowedDownButtonsMask != 0)
        {
            _suppressNextUpMask |= _swallowedDownButtonsMask;
            _swallowedDownButtonsMask = 0;
        }
    }

    private void ExecuteDragStepOnUiThread(
        ResizeSession session,
        PointI cursor,
        int dpi,
        bool isModifierDrag,
        long timestampMs,
        bool isFinalFinish)
    {
        if (!Win32Native.IsWindow(session.Hwnd))
        {
            OnDragWriteFailed(session, isFinalFinish);
            return;
        }

        _lastDragApplyMs = timestampMs;
        RectI targetWin = session.ComputeTargetWindowRect(cursor);

        uint flags = Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE;
        if (session.IsMove)
        {
            flags |= Win32Native.SWP_NOSIZE;
        }

        if (!Win32Native.SetWindowPos(
            session.Hwnd,
            nint.Zero,
            targetWin.Left,
            targetWin.Top,
            targetWin.Width,
            targetWin.Height,
            flags))
        {
            OnDragWriteFailed(session, isFinalFinish);
            return;
        }

        RectI actualVisibleRect;
        if (Win32Native.GetWindowRect(session.Hwnd, out Win32Native.RECT rawActual))
        {
            RectI actualWindowRect = new(rawActual.Left, rawActual.Top, rawActual.Right, rawActual.Bottom);
            if (!session.IsMove)
            {
                int prevMinW = session.LearnedMinWidth;
                int prevMinH = session.LearnedMinHeight;
                session.ObserveActualWindowRect(actualWindowRect);

                // If the target app enforced a larger minimum size on this frame, immediately re-apply
                // with the learned floor so the opposite anchor edge does not stay shifted.
                if (session.LearnedMinWidth > prevMinW || session.LearnedMinHeight > prevMinH)
                {
                    RectI clampedWin = session.ComputeTargetWindowRect(cursor);
                    if (!Win32Native.SetWindowPos(
                        session.Hwnd,
                        nint.Zero,
                        clampedWin.Left,
                        clampedWin.Top,
                        clampedWin.Width,
                        clampedWin.Height,
                        flags))
                    {
                        OnDragWriteFailed(session, isFinalFinish);
                        return;
                    }

                    if (Win32Native.GetWindowRect(session.Hwnd, out Win32Native.RECT reRead))
                    {
                        actualWindowRect = new RectI(reRead.Left, reRead.Top, reRead.Right, reRead.Bottom);
                        session.ObserveActualWindowRect(actualWindowRect);
                    }
                }
            }

            FrameInsets insets = session.Insets;
            actualVisibleRect = new RectI(
                actualWindowRect.Left + insets.Left,
                actualWindowRect.Top + insets.Top,
                actualWindowRect.Right - insets.Right,
                actualWindowRect.Bottom - insets.Bottom);
        }
        else
        {
            actualVisibleRect = session.ComputeTargetVisibleRect(cursor);
        }

        if (!isFinalFinish &&
            _dragMode != DragMode.None &&
            ReferenceEquals(_activeSession, session) &&
            !session.IsMove &&
            session.Edge != ResizeEdge.None)
        {
            WindowSnapshot[] snapshots = _windowTracker.GetSnapshot();
            var target = FindSnapshotByHwnd(snapshots, session.Hwnd);
            dpi = ResolveOverlayDpi(target?.Dpi, dpi);
            _activeDragDpi = dpi;
            if (Win32Native.DwmGetWindowAttribute(session.Hwnd, Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out Win32Native.RECT frame, System.Runtime.InteropServices.Marshal.SizeOf<Win32Native.RECT>()) == 0 &&
                frame.Right > frame.Left && frame.Bottom > frame.Top)
                actualVisibleRect = new RectI(frame.Left, frame.Top, frame.Right, frame.Bottom);
            bool occluded = isModifierDrag &&
                            !_settings.RaiseWindowOnModifierDrag &&
                            HitZoneGeometry.IsEdgeOccluded(snapshots, session.Hwnd, session.Edge, cursor);
            RectI rawBounds = HitZoneGeometry.ComputeExitRect(actualVisibleRect, session.Edge, _settings, dpi);
            RectI interactiveBounds = occluded
                ? default
                : HitZoneGeometry.ClipRectAgainstHigherOccluders(rawBounds, snapshots, session.Hwnd, session.Edge);

            if (occluded || interactiveBounds.IsEmpty)
            {
                HideActiveOverlayImmediate();
            }
            else
            {
                _overlayHost.UpdateActiveHandle(
                    new ActiveHandleState(
                        Visible: true,
                        TargetHwnd: session.Hwnd,
                        TargetVisibleRect: actualVisibleRect,
                        InteractiveBounds: interactiveBounds,
                        Edge: session.Edge,
                        Cursor: cursor,
                        Dpi: dpi,
                        IsDragging: true),
                    _settings);
            }
        }
    }

    internal static int ResolveOverlayDpi(int? targetDpi, int startDpi) =>
        targetDpi is >= 72 and <= 480 ? targetDpi.Value : startDpi;

    private void OnDragWriteFailed(ResizeSession session, bool finished)
    {
        if (!finished && ReferenceEquals(_activeSession, session))
            AbortDragAndResetState(restoreOriginalWindowRect: false);
        _windowTracker.RequestRefresh();
    }

    private void EnqueueBeginOp(nint hwnd, bool activateWindow)
    {
        _pendingDragOps.Add(new PendingDragOp(
            DragOpKind.Begin,
            Session: null,
            Hwnd: hwnd,
            RestoreRect: default,
            Cursor: default,
            ActivateWindow: activateWindow,
            Dpi: 96,
            IsModifierDrag: false));
        PostDragProcessIfNeeded();
    }

    private void EnqueueMoveOp(ResizeSession session, PointI cursor, int dpi, bool isModifierDrag)
    {
        var op = new PendingDragOp(
            DragOpKind.Move,
            Session: session,
            Hwnd: session.Hwnd,
            RestoreRect: default,
            Cursor: cursor,
            ActivateWindow: false,
            Dpi: dpi,
            IsModifierDrag: isModifierDrag);

        int count = _pendingDragOps.Count;
        if (count > 0 &&
            _pendingDragOps[count - 1].Kind == DragOpKind.Move &&
            ReferenceEquals(_pendingDragOps[count - 1].Session, session))
        {
            _pendingDragOps[count - 1] = op;
        }
        else
        {
            _pendingDragOps.Add(op);
        }

        PostDragProcessIfNeeded();
    }

    private void EnqueueFinishOp(ResizeSession session, PointI finalCursor, int dpi, bool isModifierDrag)
    {
        for (int i = _pendingDragOps.Count - 1; i >= 0; i--)
        {
            if (_pendingDragOps[i].Kind == DragOpKind.Move &&
                ReferenceEquals(_pendingDragOps[i].Session, session))
            {
                _pendingDragOps.RemoveAt(i);
            }
        }

        _pendingDragOps.Add(new PendingDragOp(
            DragOpKind.Finish,
            Session: session,
            Hwnd: session.Hwnd,
            RestoreRect: default,
            Cursor: finalCursor,
            ActivateWindow: false,
            Dpi: dpi,
            IsModifierDrag: isModifierDrag));
        PostDragProcessIfNeeded();
    }

    private void EnqueueRestoreOp(nint hwnd, RectI origRect)
    {
        for (int i = _pendingDragOps.Count - 1; i >= 0; i--)
        {
            if (_pendingDragOps[i].Hwnd == hwnd && _pendingDragOps[i].Kind != DragOpKind.Restore)
            {
                _pendingDragOps.RemoveAt(i);
            }
        }

        _pendingDragOps.Add(new PendingDragOp(
            DragOpKind.Restore,
            Session: null,
            Hwnd: hwnd,
            RestoreRect: origRect,
            Cursor: default,
            ActivateWindow: false,
            Dpi: 96,
            IsModifierDrag: false));
        PostDragProcessIfNeeded();
    }

    private void CancelHoverForPassThrough()
    {
        if (_hysteresis.State is HysteresisState.Engaged or HysteresisState.Grace)
        {
            HideActiveOverlayImmediate();
            _hysteresis.CancelToIdle();
            _edgeBrake.Reset();
            EnsureMaintenanceTimerState();
        }
    }

    private void SyncHoverOverlay(HysteresisUpdate update, bool immediateHideOnly)
    {
        if (update.State == HysteresisState.Engaged &&
            update.TargetWindow is not null &&
            update.Edge != ResizeEdge.None)
        {
            if (update.ActiveCushionRect.IsEmpty ||
                HitZoneGeometry.IsEdgeOccluded(_windowTracker.GetSnapshot(), update.TargetWindow.Hwnd, update.Edge, _lastPointerCursor))
            {
                HideActiveOverlayImmediate();
                return;
            }

            if (!immediateHideOnly)
            {
                PostActiveOverlayUpdate(new ActiveHandleState(
                    Visible: true,
                    TargetHwnd: update.TargetWindow.Hwnd,
                    TargetVisibleRect: update.TargetWindow.VisibleRect,
                    InteractiveBounds: update.ActiveCushionRect,
                    Edge: update.Edge,
                    Cursor: _lastPointerCursor,
                    Dpi: update.TargetWindow.Dpi,
                    IsDragging: false));
            }
        }
        else if (update.State == HysteresisState.Grace &&
                 _hysteresis.ActiveHwnd != nint.Zero &&
                 _hysteresis.ActiveEdge != ResizeEdge.None)
        {
            if (_hysteresis.ActiveExitRect.IsEmpty ||
                HitZoneGeometry.IsEdgeOccluded(_windowTracker.GetSnapshot(), _hysteresis.ActiveHwnd, _hysteresis.ActiveEdge, _lastPointerCursor))
            {
                HideActiveOverlayImmediate();
                return;
            }

            if (!immediateHideOnly)
            {
                int dpi = _hysteresis.ActiveDpi > 0 ? _hysteresis.ActiveDpi : 96;
                PostActiveOverlayUpdate(new ActiveHandleState(
                    Visible: true,
                    TargetHwnd: _hysteresis.ActiveHwnd,
                    TargetVisibleRect: _hysteresis.ActiveVisibleRect,
                    InteractiveBounds: _hysteresis.ActiveExitRect,
                    Edge: _hysteresis.ActiveEdge,
                    Cursor: _lastPointerCursor,
                    Dpi: dpi,
                    IsDragging: false));
            }
        }
        else
        {
            HideActiveOverlayImmediate();
        }
    }

    private void PostActiveOverlayForDrag(RectI visibleRect, PointI cursor, bool isOccluded)
    {
        ResizeSession? session = _activeSession;
        if (session is null || isOccluded || session.Edge == ResizeEdge.None)
        {
            HideActiveOverlayImmediate();
            return;
        }

        RectI rawBounds = HitZoneGeometry.ComputeExitRect(visibleRect, session.Edge, _settings, _activeDragDpi);
        RectI interactiveBounds = HitZoneGeometry.ClipRectAgainstHigherOccluders(
            rawBounds,
            _windowTracker.GetSnapshot(),
            session.Hwnd,
            session.Edge);
        if (interactiveBounds.IsEmpty)
        {
            HideActiveOverlayImmediate();
            return;
        }

        PostActiveOverlayUpdate(new ActiveHandleState(
            Visible: true,
            TargetHwnd: session.Hwnd,
            TargetVisibleRect: visibleRect,
            InteractiveBounds: interactiveBounds,
            Edge: session.Edge,
            Cursor: cursor,
            Dpi: _activeDragDpi,
            IsDragging: true));
    }

    private void PostActiveOverlayUpdate(ActiveHandleState state)
    {
        _pendingOverlayState = state;
        _hasPendingOverlayState = true;

        nint h = _messageWindow.Handle;
        if (h != nint.Zero && Interlocked.Exchange(ref _overlayDispatchPending, 1) == 0)
        {
            Win32Native.PostMessage(h, WM_APP_RENDER_OVERLAY, nuint.Zero, nint.Zero);
        }
    }

    private void HideActiveOverlayImmediate()
    {
        _hasPendingOverlayState = false;
        _overlayHost.HideActiveImmediate();
    }

    private void HideAllOverlaysClean()
    {
        _hasPendingOverlayState = false;
        _overlayHost.HideAll();
    }

    private void PostDragProcessIfNeeded()
    {
        nint h = _messageWindow.Handle;
        if (h != nint.Zero && Interlocked.Exchange(ref _dragDispatchPending, 1) == 0)
        {
            Win32Native.PostMessage(h, WM_APP_PROCESS_DRAG, nuint.Zero, nint.Zero);
        }
    }

    private void EnsureMaintenanceTimerState()
    {
        bool needTimer =
            (_dragMode != DragMode.None && _throttledMoveOp.HasValue) ||
            _hysteresis.State is HysteresisState.Grace or HysteresisState.Cooldown;

        if (needTimer && !_maintenanceTimer.Enabled)
        {
            _maintenanceTimer.Start();
        }
        else if (!needTimer && _maintenanceTimer.Enabled)
        {
            _maintenanceTimer.Stop();
        }
    }

    private void OnMaintenanceTimerTick(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_started)
        {
            _maintenanceTimer.Stop();
            return;
        }

        long nowMs = InputHookService.GetMonotonicMs();

        if (_dragMode != DragMode.None && _activeSession is not null)
        {
            if (_throttledMoveOp is PendingDragOp op &&
                ReferenceEquals(op.Session, _activeSession) &&
                nowMs - _lastDragApplyMs >= DragCoalesceIntervalMs)
            {
                _throttledMoveOp = null;
                ExecuteDragStepOnUiThread(op.Session!, op.Cursor, op.Dpi, op.IsModifierDrag, nowMs, isFinalFinish: false);
            }

            EnsureMaintenanceTimerState();
            return;
        }

        if (_hysteresis.State is HysteresisState.Grace or HysteresisState.Cooldown)
        {
            HysteresisUpdate update = _hysteresis.UpdatePointer(
                _windowTracker.GetSnapshot(),
                _lastPointerCursor,
                nowMs,
                _settings);
            SyncHoverOverlay(update, immediateHideOnly: false);
        }

        EnsureMaintenanceTimerState();
    }

    private static WindowSnapshot? FindSnapshotByHwnd(WindowSnapshot[] snapshots, nint hwnd)
    {
        for (int i = 0; i < snapshots.Length; i++)
        {
            if (snapshots[i].Hwnd == hwnd)
                return snapshots[i];
        }

        return null;
    }

    private static void ActivateWindowIfNeeded(nint hwnd)
    {
        nint fg = Win32Native.GetForegroundWindow();
        if (fg == hwnd)
            return;

        if (Win32Native.SetForegroundWindow(hwnd))
            return;

        uint fgThread = fg != nint.Zero ? Win32Native.GetWindowThreadProcessId(fg, out _) : 0;
        uint curThread = Win32Native.GetCurrentThreadId();
        bool attached = false;

        try
        {
            if (fgThread != 0 && fgThread != curThread)
            {
                attached = Win32Native.AttachThreadInput(curThread, fgThread, fAttach: true);
            }

            if (!Win32Native.SetForegroundWindow(hwnd))
            {
                Win32Native.BringWindowToTop(hwnd);
                Win32Native.SetWindowPos(
                    hwnd,
                    Win32Native.HWND_TOP,
                    0,
                    0,
                    0,
                    0,
                    Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE);
            }
        }
        finally
        {
            if (attached)
            {
                Win32Native.AttachThreadInput(curThread, fgThread, fAttach: false);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _pendingDragOps.Clear();
        _throttledMoveOp = null;
        _hasPendingOverlayState = false;

        _maintenanceTimer.Stop();
        _maintenanceTimer.Tick -= OnMaintenanceTimerTick;
        _maintenanceTimer.Dispose();

        _overlayHost.ActiveHandleLeftButtonDown -= OnOverlayActiveLeftButtonDown;
        _windowTracker.SnapshotsUpdated -= OnTrackerSnapshotsUpdated;

        _inputHooks.Dispose();
        _windowTracker.Dispose();
        _messageWindow.Dispose();
        _overlayHost.HideAll();
    }

    private sealed class HookSink : IInputHookSink
    {
        private readonly ResizeCoordinator _owner;

        public HookSink(ResizeCoordinator owner) => _owner = owner;

        public BrakeResult OnHookMouseMove(PointI rawCursor, long timestampMs) =>
            _owner.HandleHookMouseMove(rawCursor, timestampMs);

        public bool OnHookMouseButtonDown(ModifierButton button, PointI cursor, long timestampMs) =>
            _owner.HandleHookMouseButtonDown(button, cursor, timestampMs);

        public bool OnHookMouseButtonUp(ModifierButton button, PointI cursor, long timestampMs) =>
            _owner.HandleHookMouseButtonUp(button, cursor, timestampMs);

        public void OnHookMiddleButtonDown(PointI cursor, long timestampMs) =>
            _owner.HandleHookMiddleButtonDown(cursor, timestampMs);

        public void OnHookMouseWheel(PointI cursor, long timestampMs) =>
            _owner.HandleHookMouseWheel(cursor, timestampMs);

        public bool OnHookEscapePressed(long timestampMs) =>
            _owner.HandleHookEscapePressed(timestampMs);

        public bool OnHookPauseHotkeyPressed() =>
            _owner.HandleHookPauseHotkeyPressed();
    }

    private sealed class MessageRelayWindow : NativeWindow, IDisposable
    {
        private readonly ResizeCoordinator _owner;

        public MessageRelayWindow(ResizeCoordinator owner) => _owner = owner;

        public void EnsureCreated()
        {
            if (Handle != nint.Zero)
                return;

            CreateHandle(new CreateParams
            {
                Caption = "EdgeGrip.MessageRelay",
                Parent = Win32Native.HWND_MESSAGE
            });
        }

        protected override void WndProc(ref Message m)
        {
            switch ((uint)m.Msg)
            {
                case WM_APP_SNAPSHOTS_UPDATED:
                    _owner.HandleSnapshotsUpdatedOnUiThread();
                    return;

                case WM_APP_RENDER_OVERLAY:
                    _owner.HandleRenderOverlayOnUiThread();
                    return;

                case WM_APP_PROCESS_DRAG:
                    _owner.HandleProcessDragOnUiThread();
                    return;
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != nint.Zero)
            {
                DestroyHandle();
            }
        }
    }
}
