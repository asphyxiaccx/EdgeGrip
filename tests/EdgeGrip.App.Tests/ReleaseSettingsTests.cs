using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using EdgeGrip.App.UI;
using EdgeGrip.Core;

namespace EdgeGrip.App.Tests;

internal sealed class ReleaseSettingsTests
{
    [TestFact]
    public void EachUiStringHasEnglishAndChineseText()
    {
        foreach (TextId id in Enum.GetValues<TextId>())
        {
            Assert.True(Strings.En.TryGetValue(id, out string? en) && !string.IsNullOrWhiteSpace(en), id.ToString());
            Assert.True(Strings.Zh.TryGetValue(id, out string? zh) && !string.IsNullOrWhiteSpace(zh), id.ToString());
        }

        Assert.NotEqual(Strings.En[TextId.OpenSettings], Strings.Zh[TextId.OpenSettings]);
    }

    [TestFact]
    public void AutoUsesChineseUiCulturesAndFallsBackToEnglish()
    {
        foreach (string name in new[] { "zh-CN", "zh-TW", "zh-Hant-HK", "zh" })
            Assert.Equal(UiLanguage.Chinese, Strings.ResolveLanguage(UiLanguage.Auto, CultureInfo.GetCultureInfo(name)));

        foreach (string name in new[] { "en-US", "ja-JP", "fr-CA", "yue-HK", "ar-SA", "" })
            Assert.Equal(UiLanguage.English, Strings.ResolveLanguage(UiLanguage.Auto, CultureInfo.GetCultureInfo(name)));

        Assert.Equal(UiLanguage.English, Strings.ResolveLanguage(UiLanguage.English, CultureInfo.GetCultureInfo("zh-CN")));
        Assert.Equal(UiLanguage.Chinese, Strings.ResolveLanguage(UiLanguage.Chinese, CultureInfo.GetCultureInfo("en-US")));
    }

    [TestFact]
    public void EditionAndLanguageRoundTripAndOldConfigurationKeepsProBehavior()
    {
        string dir = Directory.CreateTempSubdirectory("edgegrip-release-settings-").FullName;
        string path = Path.Combine(dir, "settings.json");
        try
        {
            File.WriteAllText(path, """{"ModifierKey":"Win","OutwardHaloDp":17}""");
            AppSettings old = SettingsStore.LoadFromFile(path);
            Assert.Equal(EditionMode.Pro, old.EditionMode);
            Assert.Equal(UiLanguage.Auto, old.UiLanguage);
            Assert.Equal(17, old.OutwardHaloDp);

            AppSettings copy = old.Clone();
            copy.EditionMode = EditionMode.Lite;
            copy.UiLanguage = UiLanguage.Chinese;
            SettingsStore.SaveToFile(copy, path);
            string json = File.ReadAllText(path);
            Assert.True(json.Contains("\"Lite\"") && json.Contains("\"Chinese\""));
            Assert.False(json.Contains(nameof(AppSettings.SupportsModifierShortcuts)));
            AppSettings loaded = SettingsStore.LoadFromFile(path);
            Assert.Equal(EditionMode.Lite, loaded.EditionMode);
            Assert.Equal(UiLanguage.Chinese, loaded.UiLanguage);
            Assert.Equal(ModifierTrigger.Win, loaded.ModifierKey);
            Assert.False(loaded.ModifierResizeEnabled);

            loaded.UiLanguage = (UiLanguage)99;
            loaded.EditionMode = (EditionMode)99;
            loaded.Clamp();
            Assert.Equal(UiLanguage.Auto, loaded.UiLanguage);
            Assert.Equal(EditionMode.Pro, loaded.EditionMode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestFact]
    public void FirstRunIsClaimedOnceAndLeavesAnExistingFileIntact()
    {
        string dir = Directory.CreateTempSubdirectory("edgegrip-first-run-").FullName;
        string path = Path.Combine(dir, "new-profile", "settings.json");
        try
        {
            int claims = 0;
            var settings = new AppSettings { UiLanguage = UiLanguage.Chinese, EditionMode = EditionMode.Lite };
            Parallel.For(0, 12, _ =>
            {
                if (SettingsStore.TryInitializeFirstRun(settings, path))
                    Interlocked.Increment(ref claims);
            });
            Assert.Equal(1, claims);
            Assert.Equal(UiLanguage.Chinese, SettingsStore.LoadFromFile(path).UiLanguage);
            Assert.False(SettingsStore.TryInitializeFirstRun(new AppSettings(), path));
            Assert.Equal(EditionMode.Lite, SettingsStore.LoadFromFile(path).EditionMode);
            File.WriteAllText(path, "previous configuration");
            Assert.False(SettingsStore.TryInitializeFirstRun(settings, path));
            Assert.Equal("previous configuration", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestFact]
    public void FirstRunTipFitsWindowsAndExplainsTheAvailableControls()
    {
        foreach (UiLanguage language in new[] { UiLanguage.English, UiLanguage.Chinese })
        {
            var settings = new AppSettings { UiLanguage = language, EditionMode = EditionMode.Lite };
            string lite = Strings.FirstRunTip(settings);
            Assert.True(lite.Contains(Strings.PauseHotkey));
            Assert.True(lite.Contains('^'));
            Assert.False(lite.Contains("Alt +"));

            settings.EditionMode = EditionMode.Pro;
            string pro = Strings.FirstRunTip(settings);
            Assert.True(pro.StartsWith(lite, StringComparison.Ordinal));
            Assert.InRange(pro.Length, lite.Length + 1, 255);
            Assert.True(pro.Contains(language == UiLanguage.Chinese ? "右键" : "right-drag"));
        }
    }

    [TestFact]
    public void LanguageSwitchUpdatesTheOpenFormAndPersistsTheSelection()
    {
        List<AppSettings> writes = [];
        using var form = new SettingsForm(new AppSettings { UiLanguage = UiLanguage.English, EditionMode = EditionMode.Lite },
            writes.Add, () => null, null, isAdmin: false);
        ComboBox selector = Descendants(form).OfType<ComboBox>()
            .Single(combo => combo.AccessibleName == Strings.En[TextId.Language]);

        Assert.Equal(Strings.En[TextId.Settings], form.Text);
        Assert.Equal("Segoe UI", form.Font.FontFamily.Name);
        Assert.Near(9.5, form.Font.SizeInPoints);
        Assert.Equal(0, writes.Count);

        selector.SelectedIndex = (int)UiLanguage.Chinese;
        Assert.Equal(Strings.Zh[TextId.Settings], form.Text);
        Assert.Equal(Strings.Zh[TextId.LanguageAuto], selector.Items[0]?.ToString());
        Assert.Equal(1, writes.Count);
        Assert.Equal(UiLanguage.Chinese, writes[0].UiLanguage);
        Assert.Equal(EditionMode.Lite, writes[0].EditionMode);

        selector.SelectedIndex = (int)UiLanguage.English;
        Assert.Equal("Segoe UI", form.Font.FontFamily.Name);
        Assert.Equal(2, writes.Count);

        form.ShowInTaskbar = false;
        form.Opacity = 0;
        form.Show();
        Application.DoEvents();
        var tabs = Descendants(form).OfType<TabControl>().Single();
        foreach (TabPage tab in tabs.TabPages)
        {
            tabs.SelectedTab = tab;
            tab.PerformLayout();
            foreach (Control control in Descendants(tab).Where(control => control is Button or CheckBox))
            {
                int textWidth = TextRenderer.MeasureText(control.Text, control.Font).Width;
                Assert.True(control.Width >= textWidth, $"'{control.Text}' needs {textWidth}px, has {control.Width}px.");
            }
        }
    }

    [TestFact]
    public void LiteDropsAllFourProFeaturesFromEditedSettings()
    {
        var settings = new AppSettings { EditionMode = EditionMode.Lite,
            DisplayMode = HandleDisplayMode.PersistentCorners, EdgeBrakeEnabled = true,
            EdgeBrakeStrength = .65, ProcessAllowlist = ["app.exe"], ProcessBlacklist = ["other.exe"],
            RaiseWindowOnModifierDrag = true, ModifierResizeEnabled = true, ModifierMoveEnabled = true };
        settings.Clamp();
        Assert.Equal(HandleDisplayMode.SmartHover, settings.DisplayMode);
        Assert.False(settings.EdgeBrakeEnabled || settings.SupportsModifierShortcuts);
        Assert.False(settings.ModifierResizeEnabled || settings.ModifierMoveEnabled || settings.RaiseWindowOnModifierDrag);
        Assert.Equal(0d, settings.EdgeBrakeStrength);
        Assert.Equal(0, settings.ProcessAllowlist.Count + settings.ProcessBlacklist.Count);
        Assert.Equal(12, settings.OutwardHaloDp);
    }

    [TestFact]
    public void DiagnosticsOnlyExposeCountsAndKnownProcessLabels()
    {
        const string secret = @"C:\Users\private-person\project-key.exe";
        var s = new AppSettings { ProcessAllowlist = [secret], ProcessBlacklist = ["private-person.exe"], CustomAccentHex = secret };
        string report = DiagnosticsReport.Build(new Version(1,0,1), new Version(10,0,15), 26100, s,
            [new DisplayMetrics(3840,2160,192),new DisplayMetrics(1920,1080,0)], secret);
        Assert.False(report.Contains("private-person") || report.Contains("project-key"));
        Assert.True(report.Contains("1920x1080 logical, 192 DPI") && report.Contains("DPI unavailable"));
        Assert.True(report.Contains("blocked 1, allowed 1") && report.Contains("other (redacted)"));
        Assert.Equal("mstsc.exe", DiagnosticsReport.ProcessLabel("MSTSC"));
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control descendant in Descendants(child))
                yield return descendant;
        }
    }
}
