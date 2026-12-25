using EdgeGrip.App.Services;
using EdgeGrip.Core;

namespace EdgeGrip.App.Tests;

internal sealed class WindowTrackerTests
{
    [TestFact]
    public void ShellClassClassifiers_IdentifyIgnoredAndOccluderClassesAccurately()
    {
        Assert.True(WindowTracker.IsIgnoredShellClass("Progman"));
        Assert.True(WindowTracker.IsIgnoredShellClass("WorkerW"));
        Assert.True(WindowTracker.IsIgnoredShellClass("ForegroundStaging"));
        Assert.True(WindowTracker.IsIgnoredShellClass("MultitaskingViewFrame"));
        Assert.True(WindowTracker.IsIgnoredShellClass("EdgeUiInputTopWndClass"));
        Assert.False(WindowTracker.IsIgnoredShellClass("Chrome_WidgetWin_1"));

        Assert.True(WindowTracker.IsShellOccluderClass("Shell_TrayWnd"));
        Assert.True(WindowTracker.IsShellOccluderClass("Shell_SecondaryTrayWnd"));
        Assert.True(WindowTracker.IsShellOccluderClass("NotifyIconOverflowWindow"));
        Assert.True(WindowTracker.IsShellOccluderClass("TopLevelWindowForOverflowXamlIsland"));
        Assert.True(WindowTracker.IsShellOccluderClass("#32768"));
        Assert.False(WindowTracker.IsShellOccluderClass("Notepad"));
    }

    [TestFact]
    public void MatchesProcessList_NormalizesExeSuffixAndIgnoresCaseAndWhitespace()
    {
        string[] list = ["code.exe", "  WindowsTerminal  ", "", "Obsidian.EXE"];

        Assert.True(WindowTracker.MatchesProcessList("Code", list));
        Assert.True(WindowTracker.MatchesProcessList("CODE.exe", list));
        Assert.True(WindowTracker.MatchesProcessList("windowsterminal.exe", list));
        Assert.True(WindowTracker.MatchesProcessList("obsidian", list));
        Assert.False(WindowTracker.MatchesProcessList("firefox.exe", list));
        Assert.False(WindowTracker.MatchesProcessList("  ", list));
        Assert.False(WindowTracker.MatchesProcessList("code.exe", Array.Empty<string>()));
    }

    [TestFact]
    public void StripExeSuffix_RemovesOnlyTrailingExeCaseInsensitively()
    {
        Assert.Equal("explorer", WindowTracker.StripExeSuffix("explorer.exe").ToString());
        Assert.Equal("EXPLORER", WindowTracker.StripExeSuffix("EXPLORER.EXE").ToString());
        Assert.Equal("my.exe.tool", WindowTracker.StripExeSuffix("my.exe.tool").ToString());
    }

    [TestFact]
    public void HasSnapshotChanged_DetectsLengthGeometryDpiEligibilityAndForegroundChanges()
    {
        var baseRect = new RectI(100, 100, 900, 700);
        var snapA = new WindowSnapshot((nint)1001, baseRect, baseRect, 96, true, true, false, "notepad.exe");
        var snapSame = new WindowSnapshot((nint)1001, baseRect, baseRect, 96, true, true, false, "notepad.exe");

        Assert.False(WindowTracker.HasSnapshotChanged([snapA], [snapSame]));
        Assert.True(WindowTracker.HasSnapshotChanged([snapA], []));
        Assert.True(WindowTracker.HasSnapshotChanged([snapA], [snapA with { Hwnd = (nint)1002 }]));
        Assert.True(WindowTracker.HasSnapshotChanged([snapA], [snapA with { VisibleRect = new RectI(101, 100, 900, 700) }]));
        Assert.True(WindowTracker.HasSnapshotChanged([snapA], [snapA with { Dpi = 144 }]));
        Assert.True(WindowTracker.HasSnapshotChanged([snapA], [snapA with { IsEligible = false }]));
        Assert.True(WindowTracker.HasSnapshotChanged([snapA], [snapA with { IsForeground = false }]));
    }

    [TestFact]
    public void WindowTracker_LifecycleAndDpiQuery_WorkCleanlyWithoutStealingFocus()
    {
        var settings = new AppSettings { OutwardHaloDp = 120 }; // intentionally unclamped
        using var tracker = new WindowTracker(settings);

        Assert.Equal(0, tracker.GetSnapshot().Length);

        int dpi = tracker.GetDpiForPoint(new PointI(0, 0));
        Assert.InRange(dpi, 72, 480);

        tracker.UpdateSettings(new AppSettings { Enabled = false });
        tracker.RequestRefresh();
        // Double dispose must be safe and idempotent
        tracker.Dispose();
    }
}
