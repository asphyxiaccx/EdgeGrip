using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace EdgeGrip.App.Tests;

internal sealed class DeploymentTests
{
    private static string FixturePath([CallerFilePath] string source = "") =>
        Path.ChangeExtension(source, ".ps1");

    [TestFact]
    public void DeploymentUsesVerifiedStagingAndOnlyTargetsItsOwnInstall()
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", FixturePath() })
            start.ArgumentList.Add(arg);
        using var fixture = Process.Start(start)!;
        var output = fixture.StandardOutput.ReadToEndAsync();
        var errors = fixture.StandardError.ReadToEndAsync();
        fixture.WaitForExit();
        Assert.Equal(0, fixture.ExitCode, output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult());
    }
}
