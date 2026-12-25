using EdgeGrip.App.UI;
using EdgeGrip.Core;

namespace EdgeGrip.App.Tests;

internal sealed class SettingsStoreTests
{
    [TestFact]
    public void SaveDoesNotShareAnotherWritersStagingFile()
    {
        string dir = Directory.CreateTempSubdirectory("edgegrip-write-").FullName;
        string path = Path.Combine(dir, "settings.json");
        try
        {
            File.WriteAllText(path + ".tmp", "fixture");
            using (File.Open(path + ".tmp", FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Parallel.For(0, 12, _ => SettingsStore.SaveToFile(new AppSettings { Enabled = false }, path));
                Assert.True(File.Exists(path));
                Assert.False(SettingsStore.LoadFromFile(path).Enabled);
            }
            Assert.Equal("fixture", File.ReadAllText(path + ".tmp"));
            Assert.Equal(1, Directory.GetFiles(dir, "*.tmp").Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestFact]
    public void SaveAndLoad_RoundTripsAllSettingsAtomically()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "edgegrip-app-tests-" + Guid.NewGuid().ToString("N"));
        string filePath = Path.Combine(tempDir, "settings.json");
        try
        {
            var original = new AppSettings
            {
                Enabled = false,
                DisplayMode = HandleDisplayMode.PersistentCorners,
                OutwardHaloDp = 18,
                ExitCushionDp = 16,
                CornerLengthDp = 30,
                EdgeBrakeEnabled = false,
                EdgeBrakeStrength = 0.62,
                HandleOpacity = 0.75,
                AmbientCornerOpacity = 0.40,
                CustomAccentHex = "#1A2B3C",
                ModifierResizeEnabled = false,
                ModifierMoveEnabled = true,
                ModifierKey = ModifierTrigger.XButton1,
                RaiseWindowOnModifierDrag = true,
                ProcessBlacklist = [@"C:\Tools\Code.exe", "code.exe", "  notepad.exe  ", ""],
                ProcessAllowlist = ["/usr/bin/Term.exe", "TERM.EXE"]
            };

            SettingsStore.SaveToFile(original, filePath);

            Assert.True(File.Exists(filePath), "settings.json should be created.");
            Assert.False(File.Exists(filePath + ".tmp"), "Temporary .tmp file must not remain after atomic move.");

            AppSettings loaded = SettingsStore.LoadFromFile(filePath, syncAutostartFromRegistry: false);
            Assert.Equal(false, loaded.Enabled);
            Assert.Equal(HandleDisplayMode.PersistentCorners, loaded.DisplayMode);
            Assert.Equal(18, loaded.OutwardHaloDp);
            Assert.Equal(16, loaded.ExitCushionDp);
            Assert.Equal(30, loaded.CornerLengthDp);
            Assert.Equal(false, loaded.EdgeBrakeEnabled);
            Assert.Near(0.62, loaded.EdgeBrakeStrength);
            Assert.Near(0.75, loaded.HandleOpacity);
            Assert.Near(0.40, loaded.AmbientCornerOpacity);
            Assert.Equal("#1A2B3C", loaded.CustomAccentHex);
            Assert.Equal(ModifierTrigger.XButton1, loaded.ModifierKey);
            Assert.Equal(true, loaded.RaiseWindowOnModifierDrag);
            Assert.Equal(2, loaded.ProcessBlacklist.Count);
            Assert.Equal("Code.exe", loaded.ProcessBlacklist[0]);
            Assert.Equal("notepad.exe", loaded.ProcessBlacklist[1]);
            Assert.Equal(1, loaded.ProcessAllowlist.Count);
            Assert.Equal("Term.exe", loaded.ProcessAllowlist[0]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void LoadFromFile_MissingOrCorruptJson_ReturnsClampedDefaults()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "edgegrip-app-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string missingPath = Path.Combine(tempDir, "missing.json");
            AppSettings fromMissing = SettingsStore.LoadFromFile(missingPath, syncAutostartFromRegistry: false);
            Assert.True(fromMissing.Enabled);
            Assert.Equal(12, fromMissing.OutwardHaloDp);

            string corruptPath = Path.Combine(tempDir, "corrupt.json");
            File.WriteAllText(corruptPath, "{ not valid json !!!");
            AppSettings fromCorrupt = SettingsStore.LoadFromFile(corruptPath, syncAutostartFromRegistry: false);
            Assert.True(fromCorrupt.Enabled);
            Assert.Equal(HandleDisplayMode.SmartHover, fromCorrupt.DisplayMode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void LoadFromFile_AllowsCommentsTrailingCommasAndClampsOutOfRangeValues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "edgegrip-app-tests-" + Guid.NewGuid().ToString("N"));
        string filePath = Path.Combine(tempDir, "settings.json");
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(filePath, """
            {
              // user comment
              "outwardHaloDp": 999,
              "exitCushionDp": -5,
              "cornerLengthDp": 2,
              "edgeBrakeStrength": 5.0,
              "handleOpacity": 0.01,
              "ambientCornerOpacity": 2.0,
              "displayMode": "PersistentCorners",
            }
            """);

            AppSettings loaded = SettingsStore.LoadFromFile(filePath, syncAutostartFromRegistry: false);
            Assert.Equal(28, loaded.OutwardHaloDp);
            Assert.Equal(0, loaded.ExitCushionDp);
            Assert.Equal(16, loaded.CornerLengthDp);
            Assert.Near(0.70, loaded.EdgeBrakeStrength);
            Assert.Near(0.30, loaded.HandleOpacity);
            Assert.Near(0.80, loaded.AmbientCornerOpacity);
            Assert.Equal(HandleDisplayMode.PersistentCorners, loaded.DisplayMode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void NormalizeProcessNameAndList_StripsDirectoriesAndDeduplicatesCaseInsensitive()
    {
        Assert.Equal(string.Empty, SettingsStore.NormalizeProcessName(null));
        Assert.Equal(string.Empty, SettingsStore.NormalizeProcessName("   "));
        Assert.Equal("msedge.exe", SettingsStore.NormalizeProcessName(@"  C:\Program Files\Edge\msedge.exe  "));
        Assert.Equal("app.exe", SettingsStore.NormalizeProcessName("dir/sub/app.exe"));

        List<string> list = SettingsStore.NormalizeProcessList([
            "  ",
            @"C:\Windows\notepad.exe",
            "NOTEPAD.EXE",
            "wt.exe",
            "foo/bar/WT.exe"
        ]);
        Assert.Equal(2, list.Count);
        Assert.Equal("notepad.exe", list[0]);
        Assert.Equal("wt.exe", list[1]);
    }
}
