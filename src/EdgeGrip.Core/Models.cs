using System.Text.Json.Serialization;

namespace EdgeGrip.Core;

public readonly record struct PointI(int X, int Y);

public readonly record struct RectI(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    public bool Contains(PointI p) =>
        !IsEmpty && p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;

    public RectI Inflate(int l, int t, int r, int b) =>
        new(Left - l, Top - t, Right + r, Bottom + b);

    public bool Intersects(RectI other) =>
        !IsEmpty && !other.IsEmpty &&
        Left < other.Right && Right > other.Left &&
        Top < other.Bottom && Bottom > other.Top;
}

public readonly record struct FrameInsets(int Left, int Top, int Right, int Bottom);

public enum ResizeEdge
{
    None = 0,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

public enum HandleDisplayMode
{
    SmartHover = 0,
    PersistentCorners = 1
}

public enum UiLanguage
{
    Auto = 0,
    English,
    Chinese
}

public enum EditionMode
{
    Lite = 0,
    Pro
}

public enum ModifierTrigger
{
    Alt = 0,
    Win = 1,
    CtrlAlt = 2,
    XButton1 = 3,
    XButton2 = 4
}

public enum HysteresisState
{
    Idle = 0,
    Engaged = 1,
    Grace = 2,
    Dragging = 3,
    Cooldown = 4
}

public sealed record WindowSnapshot(
    nint Hwnd,
    RectI VisibleRect,
    RectI WindowRect,
    int Dpi,
    bool IsEligible,
    bool IsForeground,
    bool IsElevated,
    string ProcessName
);

public sealed class AppSettings
{
    public UiLanguage UiLanguage { get; set; } = UiLanguage.Auto;
    public EditionMode EditionMode { get; set; } = EditionMode.Pro;

    [JsonIgnore]
    public bool SupportsModifierShortcuts => EditionMode == EditionMode.Pro;

    public bool Enabled { get; set; } = true;
    public HandleDisplayMode DisplayMode { get; set; } = HandleDisplayMode.SmartHover;
    public int OutwardHaloDp { get; set; } = 12;
    public int ExitCushionDp { get; set; } = 12;
    public int CornerLengthDp { get; set; } = 24;
    public bool EdgeBrakeEnabled { get; set; } = true;
    public double EdgeBrakeStrength { get; set; } = 0.45;
    public double HandleOpacity { get; set; } = 0.88;
    public double AmbientCornerOpacity { get; set; } = 0.28;
    public string? CustomAccentHex { get; set; } = null;
    public bool ModifierResizeEnabled { get; set; } = true;
    public bool ModifierMoveEnabled { get; set; } = true;
    public ModifierTrigger ModifierKey { get; set; } = ModifierTrigger.Alt;
    public bool RaiseWindowOnModifierDrag { get; set; } = false;
    public bool LaunchAtStartup { get; set; } = false;
    public List<string> ProcessBlacklist { get; set; } = new();
    public List<string> ProcessAllowlist { get; set; } = new();

    public AppSettings Clone()
    {
        return new AppSettings
        {
            UiLanguage = UiLanguage,
            EditionMode = EditionMode,
            Enabled = Enabled,
            DisplayMode = DisplayMode,
            OutwardHaloDp = OutwardHaloDp,
            ExitCushionDp = ExitCushionDp,
            CornerLengthDp = CornerLengthDp,
            EdgeBrakeEnabled = EdgeBrakeEnabled,
            EdgeBrakeStrength = EdgeBrakeStrength,
            HandleOpacity = HandleOpacity,
            AmbientCornerOpacity = AmbientCornerOpacity,
            CustomAccentHex = CustomAccentHex,
            ModifierResizeEnabled = ModifierResizeEnabled,
            ModifierMoveEnabled = ModifierMoveEnabled,
            ModifierKey = ModifierKey,
            RaiseWindowOnModifierDrag = RaiseWindowOnModifierDrag,
            LaunchAtStartup = LaunchAtStartup,
            ProcessBlacklist = ProcessBlacklist is null ? new List<string>() : new List<string>(ProcessBlacklist),
            ProcessAllowlist = ProcessAllowlist is null ? new List<string>() : new List<string>(ProcessAllowlist)
        };
    }

    public void Clamp()
    {
        OutwardHaloDp = Math.Clamp(OutwardHaloDp, 6, 28);
        ExitCushionDp = Math.Clamp(ExitCushionDp, 0, 24);
        CornerLengthDp = Math.Clamp(CornerLengthDp, 16, 40);
        EdgeBrakeStrength = double.IsNaN(EdgeBrakeStrength) || double.IsInfinity(EdgeBrakeStrength)
            ? 0.45
            : Math.Clamp(EdgeBrakeStrength, 0.0, 0.70);
        HandleOpacity = double.IsNaN(HandleOpacity) || double.IsInfinity(HandleOpacity)
            ? 0.88
            : Math.Clamp(HandleOpacity, 0.30, 1.0);
        AmbientCornerOpacity = double.IsNaN(AmbientCornerOpacity) || double.IsInfinity(AmbientCornerOpacity)
            ? 0.28
            : Math.Clamp(AmbientCornerOpacity, 0.10, 0.80);

        if (!Enum.IsDefined(UiLanguage))
            UiLanguage = UiLanguage.Auto;

        if (!Enum.IsDefined(EditionMode))
            EditionMode = EditionMode.Pro;

        if (!Enum.IsDefined(DisplayMode))
        {
            DisplayMode = HandleDisplayMode.SmartHover;
        }

        if (!Enum.IsDefined(ModifierKey))
        {
            ModifierKey = ModifierTrigger.Alt;
        }

        ProcessBlacklist ??= new List<string>();
        ProcessAllowlist ??= new List<string>();
        if (EditionMode == EditionMode.Lite)
        {
            DisplayMode = HandleDisplayMode.SmartHover;
            EdgeBrakeEnabled = false;
            EdgeBrakeStrength = 0;
            ModifierResizeEnabled = ModifierMoveEnabled = RaiseWindowOnModifierDrag = false;
            ProcessBlacklist.Clear();
            ProcessAllowlist.Clear();
        }
    }
}
