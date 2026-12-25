using EdgeGrip.Core;

namespace EdgeGrip.Core.Tests;

public static class ModelsTests
{
    [TestFact]
    public static void RectI_BasicPropertiesAndContainsHalfOpen()
    {
        var r = new RectI(100, 200, 500, 600);
        Assert.Equal(400, r.Width);
        Assert.Equal(400, r.Height);
        Assert.False(r.IsEmpty);

        Assert.True(r.Contains(new PointI(100, 200)));
        Assert.True(r.Contains(new PointI(499, 599)));
        Assert.False(r.Contains(new PointI(99, 200)));
        Assert.False(r.Contains(new PointI(100, 199)));
        Assert.False(r.Contains(new PointI(500, 200))); // half-open Right
        Assert.False(r.Contains(new PointI(100, 600))); // half-open Bottom
    }

    [TestFact]
    public static void RectI_EmptyAndInverted_NeverContainsOrIntersects()
    {
        var zero = new RectI(10, 10, 10, 50);
        var inverted = new RectI(50, 50, 10, 10);
        var normal = new RectI(0, 0, 100, 100);

        Assert.True(zero.IsEmpty);
        Assert.True(inverted.IsEmpty);
        Assert.False(zero.Contains(new PointI(10, 20)));
        Assert.False(inverted.Contains(new PointI(20, 20)));
        Assert.False(zero.Intersects(normal));
        Assert.False(inverted.Intersects(normal));
    }

    [TestFact]
    public static void RectI_InflateAndIntersects_TiledBordersDoNotIntersect()
    {
        var leftWin = new RectI(0, 0, 960, 1040);
        var rightWin = new RectI(960, 0, 1920, 1040);
        Assert.False(leftWin.Intersects(rightWin));

        var inflated = leftWin.Inflate(10, 20, 30, 40);
        Assert.Equal(new RectI(-10, -20, 990, 1080), inflated);
        Assert.True(inflated.Intersects(rightWin));
    }

    [TestFact]
    public static void AppSettings_DefaultsMatchSpec()
    {
        var s = new AppSettings();
        Assert.True(s.Enabled);
        Assert.Equal(HandleDisplayMode.SmartHover, s.DisplayMode);
        Assert.Equal(12, s.OutwardHaloDp);
        Assert.Equal(12, s.ExitCushionDp);
        Assert.Equal(24, s.CornerLengthDp);
        Assert.True(s.EdgeBrakeEnabled);
        Assert.Near(0.45, s.EdgeBrakeStrength);
        Assert.Near(0.88, s.HandleOpacity);
        Assert.Near(0.28, s.AmbientCornerOpacity);
        Assert.Null(s.CustomAccentHex);
        Assert.True(s.ModifierResizeEnabled);
        Assert.True(s.ModifierMoveEnabled);
        Assert.Equal(ModifierTrigger.Alt, s.ModifierKey);
        Assert.False(s.RaiseWindowOnModifierDrag);
        Assert.False(s.LaunchAtStartup);
        Assert.Equal(0, s.ProcessBlacklist.Count);
        Assert.Equal(0, s.ProcessAllowlist.Count);
    }

    [TestFact]
    public static void AppSettings_CloneIsDeepCopy()
    {
        var orig = new AppSettings
        {
            OutwardHaloDp = 20,
            CustomAccentHex = "#FF00AA",
            ModifierKey = ModifierTrigger.XButton1,
            ProcessBlacklist = new List<string> { "game.exe" },
            ProcessAllowlist = new List<string> { "wechat.exe" }
        };

        AppSettings copy = orig.Clone();
        copy.OutwardHaloDp = 8;
        copy.ProcessBlacklist.Add("other.exe");
        copy.ProcessAllowlist.Clear();

        Assert.Equal(20, orig.OutwardHaloDp);
        Assert.Equal("#FF00AA", orig.CustomAccentHex);
        Assert.Equal(ModifierTrigger.XButton1, orig.ModifierKey);
        Assert.Equal(1, orig.ProcessBlacklist.Count);
        Assert.Equal(1, orig.ProcessAllowlist.Count);
    }

    [TestFact]
    public static void AppSettings_ClampEnforcesAllBoundsAndNaN()
    {
        var low = new AppSettings
        {
            OutwardHaloDp = -5,
            ExitCushionDp = -3,
            CornerLengthDp = 2,
            EdgeBrakeStrength = -0.5,
            HandleOpacity = 0.01,
            AmbientCornerOpacity = 0.0,
            DisplayMode = (HandleDisplayMode)99,
            ModifierKey = (ModifierTrigger)99
        };
        low.Clamp();

        Assert.Equal(6, low.OutwardHaloDp);
        Assert.Equal(0, low.ExitCushionDp);
        Assert.Equal(16, low.CornerLengthDp);
        Assert.Near(0.0, low.EdgeBrakeStrength);
        Assert.Near(0.30, low.HandleOpacity);
        Assert.Near(0.10, low.AmbientCornerOpacity);
        Assert.Equal(HandleDisplayMode.SmartHover, low.DisplayMode);
        Assert.Equal(ModifierTrigger.Alt, low.ModifierKey);

        var high = new AppSettings
        {
            OutwardHaloDp = 100,
            ExitCushionDp = 100,
            CornerLengthDp = 100,
            EdgeBrakeStrength = 0.99,
            HandleOpacity = 2.0,
            AmbientCornerOpacity = 1.5
        };
        high.Clamp();

        Assert.Equal(28, high.OutwardHaloDp);
        Assert.Equal(24, high.ExitCushionDp);
        Assert.Equal(40, high.CornerLengthDp);
        Assert.Near(0.70, high.EdgeBrakeStrength);
        Assert.Near(1.0, high.HandleOpacity);
        Assert.Near(0.80, high.AmbientCornerOpacity);

        var nan = new AppSettings
        {
            EdgeBrakeStrength = double.NaN,
            HandleOpacity = double.PositiveInfinity,
            AmbientCornerOpacity = double.NegativeInfinity
        };
        nan.Clamp();
        Assert.Near(0.45, nan.EdgeBrakeStrength);
        Assert.Near(0.88, nan.HandleOpacity);
        Assert.Near(0.28, nan.AmbientCornerOpacity);
    }
}
