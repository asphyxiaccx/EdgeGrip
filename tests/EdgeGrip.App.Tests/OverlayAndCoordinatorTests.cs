using System.Drawing;
using EdgeGrip.App.Overlay;
using EdgeGrip.App.Services;
using EdgeGrip.Core;

namespace EdgeGrip.App.Tests;

internal sealed class FakeOverlayHost : IOverlayHost
{
    public int UpdateActiveCalls { get; private set; }
    public int UpdateAmbientCalls { get; private set; }
    public int HideActiveImmediateCalls { get; private set; }
    public int HideAllCalls { get; private set; }
    public bool Disposed { get; private set; }

    public event Action<PointI>? ActiveHandleLeftButtonDown;

    public void UpdateActiveHandle(ActiveHandleState state, AppSettings settings) => UpdateActiveCalls++;
    public void UpdateAmbientTarget(WindowSnapshot? foregroundEligible, AppSettings settings) => UpdateAmbientCalls++;
    public void HideActiveImmediate() => HideActiveImmediateCalls++;
    public void HideAll() => HideAllCalls++;
    public void SimulateActiveClick(PointI pt) => ActiveHandleLeftButtonDown?.Invoke(pt);
    public void Dispose() => Disposed = true;
}

internal sealed class OverlayAndCoordinatorTests
{
    [TestFact]
    public void MixedDpiOverlayUsesDestinationAndRetainsFallbackWhileTrackerCatchesUp()
    {
        Assert.Equal(96, ResizeCoordinator.ResolveOverlayDpi(96, 168));
        Assert.Equal(168, ResizeCoordinator.ResolveOverlayDpi(168, 96));
        Assert.Equal(168, ResizeCoordinator.ResolveOverlayDpi(null, 168));
        Assert.Equal(96, ResizeCoordinator.ResolveOverlayDpi(0, 96));
    }

    [TestFact]
    public void MissingMonitorBoundsDoNotClassifyBorderlessWindowAsFullscreen()
    {
        var left = new RectI(-1920, 0, 0, 1080);
        Assert.False(WindowTracker.CoversMonitor(left, default));
        Assert.True(WindowTracker.CoversMonitor(left, left));
        Assert.False(WindowTracker.CoversMonitor(new RectI(-1900, 0, 0, 1080), left));
    }

    [TestFact]
    public void IntegrityFullscreenAndRemoteExclusionsPrecedeAppRules()
    {
        Assert.True(WindowTracker.ExcludeTarget(false, true, false, "editor.exe"));
        Assert.False(WindowTracker.ExcludeTarget(true, true, false, "editor.exe"));
        Assert.True(WindowTracker.ExcludeTarget(true, false, true, "game.exe"));
        Assert.True(WindowTracker.ExcludeTarget(false, false, false, "MSTSC.EXE"));
        Assert.True(WindowTracker.ExcludeTarget(false, false, false, "parsecd"));
        Assert.False(WindowTracker.ExcludeTarget(false, false, false, "mstsc-notes.exe"));
    }

    [TestFact]
    public void TryParseHexColor_HandlesValidAndInvalidInputs()
    {
        Assert.True(HandleOverlayManager.TryParseHexColor("#3A7BD5", out Color c1));
        Assert.Equal(255, c1.A);
        Assert.Equal(0x3A, c1.R);
        Assert.Equal(0x7B, c1.G);
        Assert.Equal(0xD5, c1.B);

        Assert.True(HandleOverlayManager.TryParseHexColor("  ff8800 ", out Color c2));
        Assert.Equal(255, c2.R);
        Assert.Equal(0x88, c2.G);
        Assert.Equal(0x00, c2.B);

        Assert.False(HandleOverlayManager.TryParseHexColor("#FFF", out _));
        Assert.False(HandleOverlayManager.TryParseHexColor("nothex", out _));
        Assert.False(HandleOverlayManager.TryParseHexColor("", out _));
    }

    [TestFact]
    public void OverlayGeometryAndColorMath_ProduceBoundedDeterministicResults()
    {
        Assert.Throws<AssertionException>(() => Assert.Near(0, double.NaN));
        RectI overlap = HandleOverlayManager.IntersectRects(new RectI(10, 20, 100, 120), new RectI(50, 10, 150, 80));
        Assert.Equal(new RectI(50, 20, 100, 80), overlap);

        RectI disjoint = HandleOverlayManager.IntersectRects(new RectI(0, 0, 10, 10), new RectI(10, 0, 20, 10));
        Assert.True(disjoint.IsEmpty);

        Assert.True(HandleOverlayManager.IsEdgeHandle(ResizeEdge.Left));
        Assert.True(HandleOverlayManager.IsEdgeHandle(ResizeEdge.Right));
        Assert.True(HandleOverlayManager.IsEdgeHandle(ResizeEdge.Top));
        Assert.True(HandleOverlayManager.IsEdgeHandle(ResizeEdge.Bottom));
        Assert.False(HandleOverlayManager.IsEdgeHandle(ResizeEdge.TopLeft));
        Assert.False(HandleOverlayManager.IsEdgeHandle(ResizeEdge.None));

        Assert.Near(0.0, HandleOverlayManager.EaseOutCubic(-0.5f));
        Assert.Near(1.0, HandleOverlayManager.EaseOutCubic(1.5f));
        Assert.Near(0.875, HandleOverlayManager.EaseOutCubic(0.5f));

        Color c = Color.FromArgb(255, 100, 120, 140);
        Assert.Equal(0, HandleOverlayManager.WithAlpha(c, -1f).A);
        Assert.Equal(255, HandleOverlayManager.WithAlpha(c, 2f).A);
        Assert.Equal(128, HandleOverlayManager.WithAlpha(c, 0.5f).A);

        Color lighter = HandleOverlayManager.BlendWithWhite(c, 0.5f);
        Assert.True(lighter.R > c.R && lighter.G > c.G && lighter.B > c.B);

        Color darker = HandleOverlayManager.Darken(c, 0.5f);
        Assert.Equal(50, darker.R);
        Assert.Equal(60, darker.G);
        Assert.Equal(70, darker.B);
    }

    [TestFact]
    public void InputHookService_MonotonicClockIsNonDecreasing()
    {
        long t1 = InputHookService.GetMonotonicMs();
        Thread.Sleep(5);
        long t2 = InputHookService.GetMonotonicMs();
        Assert.True(t2 >= t1, $"Expected monotonic clock {t2} >= {t1}");
    }

    [TestFact]
    public void ResizeCoordinator_ValidatesArgsClampsSettingsAndTracksPauseStateWithoutInstallingHooks()
    {
        Assert.Throws<ArgumentNullException>(() => new ResizeCoordinator(null!, new FakeOverlayHost()));
        Assert.Throws<ArgumentNullException>(() => new ResizeCoordinator(new AppSettings(), null!));

        var fakeOverlay = new FakeOverlayHost();
        var initial = new AppSettings { Enabled = true, OutwardHaloDp = 500 };

        using var coordinator = new ResizeCoordinator(initial, fakeOverlay);
        Assert.False(coordinator.IsPaused);
        Assert.Equal(28, coordinator.CurrentSettings.OutwardHaloDp);

        List<bool> pauseEvents = new();
        coordinator.PausedChanged += p => pauseEvents.Add(p);

        coordinator.SetPaused(true);
        coordinator.SetPaused(true); // idempotent
        Assert.True(coordinator.IsPaused);
        Assert.Equal(1, pauseEvents.Count);
        Assert.True(pauseEvents[0]);
        Assert.True(fakeOverlay.HideAllCalls >= 1);

        coordinator.TogglePaused();
        Assert.False(coordinator.IsPaused);
        Assert.Equal(2, pauseEvents.Count);
        Assert.False(pauseEvents[1]);

        coordinator.UpdateSettings(new AppSettings { Enabled = false, CornerLengthDp = 4 });
        Assert.True(coordinator.IsPaused);
        Assert.Equal(16, coordinator.CurrentSettings.CornerLengthDp);
        Assert.Equal(3, pauseEvents.Count);
        Assert.True(pauseEvents[2]);
    }
}
