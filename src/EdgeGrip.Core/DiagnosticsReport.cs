using System.Text;

namespace EdgeGrip.Core;

public readonly record struct DisplayMetrics(int Width, int Height, int Dpi);

public static class DiagnosticsReport
{
    // Only public, fixed labels can reach the clipboard. Even a bare executable
    // name can contain a person's name, a project title or a license key.
    public static string ProcessLabel(string? name) => name?.ToLowerInvariant() switch
    {
        "mstsc" or "mstsc.exe" => "mstsc.exe",
        "parsec" or "parsec.exe" or "parsecd" or "parsecd.exe" => "Parsec",
        "chrome" or "chrome.exe" => "chrome.exe",
        "msedge" or "msedge.exe" => "msedge.exe",
        null or "" => "none observed",
        _ => "other (redacted)"
    };

    public static string Build(Version version, Version runtime, int osBuild, AppSettings current,
        IEnumerable<DisplayMetrics> displays, string? lastSkipped)
    {
        var settings = current.Clone();
        settings.Clamp();
        var report = new StringBuilder()
            .AppendLine($"EdgeGrip {version.Major}.{version.Minor}.{Math.Max(version.Build, 0)} {settings.EditionMode}")
            .AppendLine($".NET {runtime} | Windows build {osBuild}")
            .AppendLine($"Mode {settings.DisplayMode} | outward {settings.OutwardHaloDp} dp | cushion {settings.ExitCushionDp} dp")
            .AppendLine($"App rules: blocked {settings.ProcessBlacklist.Count}, allowed {settings.ProcessAllowlist.Count}")
            .AppendLine($"Last skipped foreground app: {ProcessLabel(lastSkipped)}");
        int index = 0;
        foreach (var display in displays)
        {
            string scale = display.Dpi > 0
                ? $"{Math.Round(display.Width * 96d / display.Dpi)}x{Math.Round(display.Height * 96d / display.Dpi)} logical, {display.Dpi} DPI"
                : "DPI unavailable";
            report.AppendLine($"Display {++index}: {display.Width}x{display.Height} physical, {scale}");
        }
        return report.ToString();
    }
}
