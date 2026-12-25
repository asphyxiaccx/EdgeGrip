using System.Runtime.InteropServices;
using EdgeGrip.App.Native;
using EdgeGrip.Core;

namespace EdgeGrip.App.Services;

internal sealed class WindowTracker : IDisposable
{
    private readonly uint _currentPid;
    private readonly bool _currentProcessElevated;
    private readonly nint _wakeEvent;
    private readonly ManualResetEventSlim _initialReady = new(false);

    private volatile AppSettings _settings;
    private volatile WindowSnapshot[] _snapshots = [];
    private volatile string? _lastExternalForegroundProcessName;
    private volatile bool _stopRequested;

    private Thread? _workerThread;
    private int _externalRefreshRequested;
    private int _started;
    private int _disposed;

    // Worker-thread-only state (never touched outside worker thread after Start)
    private readonly List<nint> _winEventHooks = new();
    private readonly List<Win32Native.WinEventDelegate> _winEventDelegates = new();
    private readonly List<WindowSnapshot> _scratchSnapshots = new(32);
    private readonly HashSet<nint> _seenHwnds = new(32);
    private readonly Dictionary<nint, CachedProcessInfo> _processCache = new(32);
    private readonly Dictionary<nint, CachedHitTest> _hitTestCache = new(32);
    private readonly List<nint> _evictionBuffer = new(16);
    private readonly char[] _classBuffer = new char[256];
    private readonly char[] _pathBuffer = new char[1024];

    private bool _dirty;
    private bool _urgentDirty;
    private long _firstDirtyTick;
    private long _lastRebuildTick;
    private bool _d3dFullscreenGlobal;

    public event Action? SnapshotsUpdated;

    public WindowTracker(AppSettings initialSettings)
    {
        _settings = initialSettings.Clone();
        _settings.Clamp();
        _currentPid = (uint)Environment.ProcessId;
        _currentProcessElevated = DetectCurrentProcessElevated();
        _wakeEvent = Win32Native.CreateEvent(nint.Zero, bManualReset: false, bInitialState: false, lpName: null);
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0 || Volatile.Read(ref _disposed) != 0)
            return;

        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "EdgeGrip.WindowTracker"
        };
        _workerThread.Start();
        _initialReady.Wait(500);
    }

    public WindowSnapshot[] GetSnapshot() => _snapshots;

    public void UpdateSettings(AppSettings newSettings)
    {
        AppSettings cloned = newSettings.Clone();
        cloned.Clamp();
        _settings = cloned;
        RequestRefresh();
    }

    public void RequestRefresh()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        Interlocked.Exchange(ref _externalRefreshRequested, 1);
        if (_wakeEvent != nint.Zero)
        {
            Win32Native.SetEvent(_wakeEvent);
        }
    }

    public string? GetForegroundProcessName()
    {
        nint fg = Win32Native.GetForegroundWindow();
        if (fg != nint.Zero)
        {
            Win32Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid != 0 && pid != _currentPid)
            {
                char[] buf = new char[256];
                int len = Win32Native.GetClassName(fg, buf, buf.Length);
                ReadOnlySpan<char> cls = buf.AsSpan(0, Math.Max(0, len));
                if (!IsIgnoredShellClass(cls) && !IsShellOccluderClass(cls))
                {
                    uint resolvedPid = ResolveEffectivePid(fg, cls, pid);
                    (string procName, _) = QueryProcessInfoUncached(resolvedPid);
                    if (!string.IsNullOrEmpty(procName))
                    {
                        _lastExternalForegroundProcessName = procName;
                        return procName;
                    }
                }
            }
        }

        return _lastExternalForegroundProcessName;
    }

    private string? _lastSkipped;
    internal string? LastSkipped => Volatile.Read(ref _lastSkipped);

    public int GetDpiForPoint(PointI pt)
    {
        nint monitor = Win32Native.MonitorFromPoint(
            new Win32Native.POINT { X = pt.X, Y = pt.Y },
            Win32Native.MONITOR_DEFAULTTONEAREST);
        if (monitor != nint.Zero &&
            Win32Native.GetDpiForMonitor(monitor, Win32Native.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 &&
            dpiX is >= 72 and <= 480)
        {
            return (int)dpiX;
        }

        return 96;
    }

    private void WorkerLoop()
    {
        InstallWinEventHooks();
        try
        {
            RebuildSnapshot();
            _lastRebuildTick = Environment.TickCount64;
            _initialReady.Set();

            while (!_stopRequested)
            {
                while (Win32Native.PeekMessage(out Win32Native.MSG msg, nint.Zero, 0, 0, Win32Native.PM_REMOVE))
                {
                    Win32Native.TranslateMessage(in msg);
                    Win32Native.DispatchMessage(in msg);
                }

                if (_stopRequested)
                    break;

                if (Interlocked.Exchange(ref _externalRefreshRequested, 0) != 0)
                {
                    _dirty = true;
                    _urgentDirty = true;
                }

                long now = Environment.TickCount64;
                bool shouldRebuild =
                    _urgentDirty ||
                    (_dirty && (now - _firstDirtyTick >= 15 || now - _lastRebuildTick >= 20)) ||
                    (now - _lastRebuildTick >= 250);

                if (shouldRebuild)
                {
                    RebuildSnapshot();
                    _dirty = false;
                    _urgentDirty = false;
                    _lastRebuildTick = Environment.TickCount64;
                }

                if (_stopRequested)
                    break;

                now = Environment.TickCount64;
                uint waitMs;
                if (_dirty)
                {
                    long rem = 16 - (now - _firstDirtyTick);
                    waitMs = (uint)Math.Clamp(rem, 1, 16);
                }
                else
                {
                    long rem = 250 - (now - _lastRebuildTick);
                    waitMs = (uint)Math.Clamp(rem, 10, 250);
                }

                if (_externalRefreshRequested != 0)
                    continue;

                uint waitResult = Win32Native.MsgWaitForMultipleObjects(
                    1,
                    in _wakeEvent,
                    fWaitAll: false,
                    waitMs,
                    Win32Native.QS_ALLINPUT);

                if (waitResult == Win32Native.WAIT_FAILED)
                {
                    Thread.Sleep(25);
                }
            }
        }
        finally
        {
            UninstallWinEventHooks();
            _initialReady.Set();
        }
    }

    private void InstallWinEventHooks()
    {
        Win32Native.WinEventDelegate callback = OnWinEvent;
        _winEventDelegates.Add(callback);

        uint flags = Win32Native.WINEVENT_OUTOFCONTEXT | Win32Native.WINEVENT_SKIPOWNPROCESS;
        TryAddWinEventHook(Win32Native.EVENT_SYSTEM_FOREGROUND, Win32Native.EVENT_SYSTEM_FOREGROUND, callback, flags);
        TryAddWinEventHook(Win32Native.EVENT_SYSTEM_MOVESIZEEND, Win32Native.EVENT_SYSTEM_MOVESIZEEND, callback, flags);
        TryAddWinEventHook(Win32Native.EVENT_SYSTEM_MINIMIZESTART, Win32Native.EVENT_SYSTEM_MINIMIZEEND, callback, flags);
        TryAddWinEventHook(Win32Native.EVENT_OBJECT_CREATE, Win32Native.EVENT_OBJECT_REORDER, callback, flags);
        TryAddWinEventHook(Win32Native.EVENT_OBJECT_LOCATIONCHANGE, Win32Native.EVENT_OBJECT_LOCATIONCHANGE, callback, flags);
        TryAddWinEventHook(Win32Native.EVENT_OBJECT_CLOAKED, Win32Native.EVENT_OBJECT_UNCLOAKED, callback, flags);
    }

    private void TryAddWinEventHook(uint eventMin, uint eventMax, Win32Native.WinEventDelegate callback, uint flags)
    {
        nint hook = Win32Native.SetWinEventHook(eventMin, eventMax, nint.Zero, callback, 0, 0, flags);
        if (hook != nint.Zero)
        {
            _winEventHooks.Add(hook);
        }
    }

    private void UninstallWinEventHooks()
    {
        foreach (nint hook in _winEventHooks)
        {
            if (hook != nint.Zero)
            {
                Win32Native.UnhookWinEvent(hook);
            }
        }
        _winEventHooks.Clear();
        _winEventDelegates.Clear();
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (eventType >= Win32Native.EVENT_OBJECT_CREATE)
        {
            if (idObject != Win32Native.OBJID_WINDOW || idChild != Win32Native.CHILDID_SELF)
                return;

            if (eventType == Win32Native.EVENT_OBJECT_LOCATIONCHANGE && hwnd == nint.Zero)
                return;
        }

        if (!_dirty)
        {
            _dirty = true;
            _firstDirtyTick = Environment.TickCount64;
        }

        if (eventType != Win32Native.EVENT_OBJECT_LOCATIONCHANGE)
        {
            _urgentDirty = true;
        }
    }

    private void RebuildSnapshot()
    {
        AppSettings settings = _settings;
        _scratchSnapshots.Clear();
        _seenHwnds.Clear();

        _d3dFullscreenGlobal =
            Win32Native.SHQueryUserNotificationState(out Win32Native.QUERY_USER_NOTIFICATION_STATE quns) == 0 &&
            quns == Win32Native.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;

        nint foregroundHwnd = Win32Native.GetForegroundWindow();

        Win32Native.EnumWindows((hwnd, _) =>
        {
            InspectWindow(hwnd, foregroundHwnd, settings);
            return true;
        }, nint.Zero);

        EvictDeadEntries(_processCache);
        EvictDeadEntries(_hitTestCache);

        WindowSnapshot[] previous = _snapshots;
        WindowSnapshot[] next = _scratchSnapshots.ToArray();
        _snapshots = next;

        if (HasSnapshotChanged(previous, next))
        {
            SnapshotsUpdated?.Invoke();
        }
    }

    private void InspectWindow(nint hwnd, nint foregroundHwnd, AppSettings settings)
    {
        if (!Win32Native.IsWindowVisible(hwnd) || Win32Native.IsIconic(hwnd))
            return;

        if (Win32Native.GetAncestor(hwnd, Win32Native.GA_ROOT) != hwnd)
            return;

        Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _currentPid)
            return;

        int classLen = Win32Native.GetClassName(hwnd, _classBuffer, _classBuffer.Length);
        ReadOnlySpan<char> className = _classBuffer.AsSpan(0, Math.Max(0, classLen));
        if (IsIgnoredShellClass(className))
            return;

        bool isShellOccluder = IsShellOccluderClass(className);

        if (Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
            cloaked != 0)
        {
            return;
        }

        uint exStyle = unchecked((uint)Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64());
        if ((exStyle & (Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TRANSPARENT)) ==
            (Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TRANSPARENT))
        {
            return;
        }

        if (!Win32Native.GetWindowRect(hwnd, out Win32Native.RECT winRect))
            return;

        RectI windowRect = new(winRect.Left, winRect.Top, winRect.Right, winRect.Bottom);
        if (windowRect.Width <= 1 || windowRect.Height <= 1)
            return;

        Win32Native.RECT extRect;
        RectI visibleRect =
            Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS, out extRect, Marshal.SizeOf<Win32Native.RECT>()) == 0
                ? new RectI(extRect.Left, extRect.Top, extRect.Right, extRect.Bottom)
                : windowRect;

        if (visibleRect.Width <= 1 || visibleRect.Height <= 1)
            return;

        _seenHwnds.Add(hwnd);

        Win32Native.RECT monitorQueryRect = new()
        {
            Left = visibleRect.Left,
            Top = visibleRect.Top,
            Right = visibleRect.Right,
            Bottom = visibleRect.Bottom
        };

        int dpi = 96;
        RectI monitorBounds = default;
        nint hMonitor = Win32Native.MonitorFromRect(in monitorQueryRect, Win32Native.MONITOR_DEFAULTTONEAREST);
        if (hMonitor != nint.Zero)
        {
            if (Win32Native.GetDpiForMonitor(hMonitor, Win32Native.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 &&
                dpiX is >= 72 and <= 480)
            {
                dpi = (int)dpiX;
            }

            var mi = new Win32Native.MONITORINFO { cbSize = Marshal.SizeOf<Win32Native.MONITORINFO>() };
            if (Win32Native.GetMonitorInfo(hMonitor, ref mi))
            {
                monitorBounds = new RectI(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
            }
        }

        bool isForeground = hwnd == foregroundHwnd;

        if (isShellOccluder)
        {
            _scratchSnapshots.Add(new WindowSnapshot(
                hwnd,
                visibleRect,
                windowRect,
                dpi,
                IsEligible: false,
                isForeground,
                IsElevated: false,
                ProcessName: string.Empty));
            return;
        }

        uint effectivePid = ResolveEffectivePid(hwnd, className, pid);
        (string processName, bool targetElevated) = GetCachedProcessInfo(hwnd, effectivePid, pid);

        if (isForeground && !string.IsNullOrEmpty(processName))
        {
            _lastExternalForegroundProcessName = processName;
        }

        uint style = unchecked((uint)Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_STYLE).ToInt64());
        bool isZoomed = Win32Native.IsZoomed(hwnd);
        bool hasCaption = (style & Win32Native.WS_CAPTION) == Win32Native.WS_CAPTION;
        bool coversMonitor = CoversMonitor(visibleRect, monitorBounds);

        bool isFullscreen = _d3dFullscreenGlobal || (coversMonitor && !hasCaption);
        bool excluded = ExcludeTarget(_currentProcessElevated, targetElevated, isFullscreen, processName);

        bool isEligible;
        if (isZoomed || excluded || MatchesProcessList(processName, settings.ProcessBlacklist))
        {
            isEligible = false;
        }
        else if (MatchesProcessList(processName, settings.ProcessAllowlist))
        {
            isEligible = true;
        }
        else if ((style & Win32Native.WS_THICKFRAME) != 0)
        {
            isEligible = true;
        }
        else
        {
            isEligible = ProbeFramelessResizable(hwnd, exStyle, visibleRect, dpi);
        }

        if (isForeground && !isEligible)
            Volatile.Write(ref _lastSkipped, processName);

        _scratchSnapshots.Add(new WindowSnapshot(
            hwnd,
            visibleRect,
            windowRect,
            dpi,
            isEligible,
            isForeground,
            targetElevated,
            processName));
    }

    internal static bool CoversMonitor(RectI window, RectI monitor) =>
        !monitor.IsEmpty && window.Left <= monitor.Left && window.Top <= monitor.Top &&
        window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;

    internal static bool ExcludeTarget(bool currentElevated, bool targetElevated, bool fullscreen, string process) =>
        fullscreen || (!currentElevated && targetElevated) ||
        StripExeSuffix(process.AsSpan()).Equals("mstsc", StringComparison.OrdinalIgnoreCase) ||
        StripExeSuffix(process.AsSpan()).Equals("parsecd", StringComparison.OrdinalIgnoreCase) ||
        StripExeSuffix(process.AsSpan()).Equals("parsec", StringComparison.OrdinalIgnoreCase);

    private bool ProbeFramelessResizable(nint hwnd, uint exStyle, RectI visibleRect, int dpi)
    {
        if ((exStyle & (Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE)) != 0)
            return false;

        int minW = HitZoneGeometry.ScaleDp(200, dpi);
        int minH = HitZoneGeometry.ScaleDp(120, dpi);
        if (visibleRect.Width < minW || visibleRect.Height < minH)
            return false;

        long now = Environment.TickCount64;
        if (_hitTestCache.TryGetValue(hwnd, out CachedHitTest cached))
        {
            if (cached.IsResizable)
                return true;

            if (now - cached.TimestampMs < 3000 &&
                Math.Abs(cached.Width - visibleRect.Width) < 20 &&
                Math.Abs(cached.Height - visibleRect.Height) < 20)
            {
                return false;
            }
        }

        if (Win32Native.IsHungAppWindow(hwnd))
            return false;

        int insetA = Math.Clamp(HitZoneGeometry.ScaleDp(2, dpi), 1, Math.Max(1, Math.Min(visibleRect.Width, visibleRect.Height) / 4));
        int insetB = Math.Clamp(HitZoneGeometry.ScaleDp(4, dpi), insetA + 1, Math.Max(insetA + 1, Math.Min(visibleRect.Width, visibleRect.Height) / 4));
        int midY = visibleRect.Top + visibleRect.Height / 2;

        bool resizable =
            ProbeNcHitTestPoint(hwnd, visibleRect.Right - 1, visibleRect.Bottom - 1) ||
            ProbeNcHitTestPoint(hwnd, visibleRect.Right - 1, midY) ||
            ProbeNcHitTestPoint(hwnd, visibleRect.Right - insetA, visibleRect.Bottom - insetA) ||
            ProbeNcHitTestPoint(hwnd, visibleRect.Right - insetA, midY) ||
            ProbeNcHitTestPoint(hwnd, visibleRect.Right - insetB, visibleRect.Bottom - insetB) ||
            ProbeNcHitTestPoint(hwnd, visibleRect.Right - insetB, midY);

        _hitTestCache[hwnd] = new CachedHitTest(resizable, visibleRect.Width, visibleRect.Height, now);
        return resizable;
    }

    private static bool ProbeNcHitTestPoint(nint hwnd, int x, int y)
    {
        nint lParam = Win32Native.MakeLParam(x, y);
        nint sendResult = Win32Native.SendMessageTimeout(
            hwnd,
            Win32Native.WM_NCHITTEST,
            nint.Zero,
            lParam,
            Win32Native.SMTO_ABORTIFHUNG | Win32Native.SMTO_NORMAL,
            25,
            out nint htResult);

        if (sendResult == nint.Zero)
            return false;

        long code = htResult.ToInt64();
        return code is >= Win32Native.HTLEFT and <= Win32Native.HTBOTTOMRIGHT;
    }

    private (string ProcessName, bool IsElevated) GetCachedProcessInfo(nint hwnd, uint namePid, uint elevationPid)
    {
        if (_processCache.TryGetValue(hwnd, out CachedProcessInfo cached) &&
            cached.NamePid == namePid &&
            cached.ElevationPid == elevationPid)
        {
            return (cached.ProcessName, cached.IsElevated);
        }

        (string name, bool nameElevated) = QueryProcessInfoWithReusableBuffer(namePid);
        bool elevated = namePid == elevationPid
            ? nameElevated
            : QueryProcessInfoWithReusableBuffer(elevationPid).IsElevated;

        _processCache[hwnd] = new CachedProcessInfo(namePid, elevationPid, name, elevated);
        return (name, elevated);
    }

    private (string ProcessName, bool IsElevated) QueryProcessInfoWithReusableBuffer(uint pid)
    {
        nint hProc = Win32Native.OpenProcess(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, pid);
        if (hProc == nint.Zero)
        {
            bool accessDenied = Marshal.GetLastWin32Error() == Win32Native.ERROR_ACCESS_DENIED;
            return (string.Empty, accessDenied);
        }

        try
        {
            string procName = string.Empty;
            uint size = (uint)_pathBuffer.Length;
            if (Win32Native.QueryFullProcessImageName(hProc, 0, _pathBuffer, ref size) && size > 0)
            {
                ReadOnlySpan<char> fullPath = _pathBuffer.AsSpan(0, (int)size);
                procName = Path.GetFileName(fullPath).ToString();
            }

            bool elevated = QueryTokenElevation(hProc);
            return (procName, elevated);
        }
        finally
        {
            Win32Native.CloseHandle(hProc);
        }
    }

    private static (string ProcessName, bool IsElevated) QueryProcessInfoUncached(uint pid)
    {
        nint hProc = Win32Native.OpenProcess(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, pid);
        if (hProc == nint.Zero)
        {
            bool accessDenied = Marshal.GetLastWin32Error() == Win32Native.ERROR_ACCESS_DENIED;
            return (string.Empty, accessDenied);
        }

        try
        {
            string procName = string.Empty;
            char[] buf = new char[1024];
            uint size = (uint)buf.Length;
            if (Win32Native.QueryFullProcessImageName(hProc, 0, buf, ref size) && size > 0)
            {
                procName = Path.GetFileName(buf.AsSpan(0, (int)size)).ToString();
            }

            bool elevated = QueryTokenElevation(hProc);
            return (procName, elevated);
        }
        finally
        {
            Win32Native.CloseHandle(hProc);
        }
    }

    private static bool QueryTokenElevation(nint hProc)
    {
        if (!Win32Native.OpenProcessToken(hProc, Win32Native.TOKEN_QUERY, out nint hToken))
        {
            return Marshal.GetLastWin32Error() == Win32Native.ERROR_ACCESS_DENIED;
        }

        try
        {
            if (Win32Native.GetTokenInformation(
                    hToken,
                    Win32Native.TokenElevation,
                    out Win32Native.TOKEN_ELEVATION elevation,
                    Marshal.SizeOf<Win32Native.TOKEN_ELEVATION>(),
                    out _))
            {
                return elevation.TokenIsElevated != 0;
            }

            return false;
        }
        finally
        {
            Win32Native.CloseHandle(hToken);
        }
    }

    private static bool DetectCurrentProcessElevated()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return QueryTokenElevation(process.Handle);
    }

    private static uint ResolveEffectivePid(nint hwnd, ReadOnlySpan<char> className, uint topPid)
    {
        if (!className.Equals("ApplicationFrameWindow", StringComparison.Ordinal))
            return topPid;

        nint coreWindow = Win32Native.FindWindowEx(hwnd, nint.Zero, "Windows.UI.Core.CoreWindow", null);
        if (coreWindow != nint.Zero)
        {
            Win32Native.GetWindowThreadProcessId(coreWindow, out uint childPid);
            if (childPid != 0)
                return childPid;
        }

        return topPid;
    }

    internal static bool IsIgnoredShellClass(ReadOnlySpan<char> className) =>
        className.Equals("Progman", StringComparison.Ordinal) ||
        className.Equals("WorkerW", StringComparison.Ordinal) ||
        className.Equals("ForegroundStaging", StringComparison.Ordinal) ||
        className.Equals("MultitaskingViewFrame", StringComparison.Ordinal) ||
        className.Equals("EdgeUiInputTopWndClass", StringComparison.Ordinal);

    internal static bool IsShellOccluderClass(ReadOnlySpan<char> className) =>
        className.Equals("Shell_TrayWnd", StringComparison.Ordinal) ||
        className.Equals("Shell_SecondaryTrayWnd", StringComparison.Ordinal) ||
        className.Equals("NotifyIconOverflowWindow", StringComparison.Ordinal) ||
        className.Equals("TopLevelWindowForOverflowXamlIsland", StringComparison.Ordinal) ||
        className.Equals("#32768", StringComparison.Ordinal);

    internal static bool MatchesProcessList(string processName, IReadOnlyList<string> list)
    {
        if (string.IsNullOrWhiteSpace(processName) || list.Count == 0)
            return false;

        ReadOnlySpan<char> target = StripExeSuffix(processName.AsSpan().Trim());
        for (int i = 0; i < list.Count; i++)
        {
            string entry = list[i];
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            ReadOnlySpan<char> candidate = StripExeSuffix(entry.AsSpan().Trim());
            if (target.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static ReadOnlySpan<char> StripExeSuffix(ReadOnlySpan<char> name)
    {
        const string exe = ".exe";
        return name.EndsWith(exe, StringComparison.OrdinalIgnoreCase)
            ? name[..^exe.Length]
            : name;
    }

    private void EvictDeadEntries<T>(Dictionary<nint, T> cache)
    {
        if (cache.Count == 0)
            return;

        _evictionBuffer.Clear();
        foreach (nint key in cache.Keys)
        {
            if (!_seenHwnds.Contains(key))
            {
                _evictionBuffer.Add(key);
            }
        }

        for (int i = 0; i < _evictionBuffer.Count; i++)
        {
            cache.Remove(_evictionBuffer[i]);
        }
    }

    internal static bool HasSnapshotChanged(WindowSnapshot[] prev, WindowSnapshot[] next)
    {
        if (prev.Length != next.Length)
            return true;

        for (int i = 0; i < prev.Length; i++)
        {
            WindowSnapshot a = prev[i];
            WindowSnapshot b = next[i];
            if (a.Hwnd != b.Hwnd ||
                a.VisibleRect != b.VisibleRect ||
                a.WindowRect != b.WindowRect ||
                a.Dpi != b.Dpi ||
                a.IsEligible != b.IsEligible ||
                a.IsForeground != b.IsForeground)
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _stopRequested = true;
        if (_wakeEvent != nint.Zero)
        {
            Win32Native.SetEvent(_wakeEvent);
        }

        if (_workerThread is not null && _workerThread.IsAlive)
        {
            _workerThread.Join(1000);
        }

        if (_wakeEvent != nint.Zero)
        {
            Win32Native.CloseHandle(_wakeEvent);
        }

        _initialReady.Dispose();
    }

    private readonly record struct CachedProcessInfo(
        uint NamePid,
        uint ElevationPid,
        string ProcessName,
        bool IsElevated);

    private readonly record struct CachedHitTest(
        bool IsResizable,
        int Width,
        int Height,
        long TimestampMs);
}
