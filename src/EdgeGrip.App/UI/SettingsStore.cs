using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using EdgeGrip.Core;
using Microsoft.Win32;

namespace EdgeGrip.App.UI;

/// <summary>
/// Persists AppSettings as atomic indented JSON under %LOCALAPPDATA%\EdgeGrip\settings.json,
/// and provides Windows autostart (HKCU Run) and administrator elevation helpers.
/// </summary>
public static class SettingsStore
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutostartValueName = "EdgeGrip";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EdgeGrip");

    public static string SettingsFilePath =>
        Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        AppSettings settings = LoadFromFile(SettingsFilePath, syncAutostartFromRegistry: true);
        settings.EditionMode = ResolveEdition(settings.EditionMode);
        settings.Clamp();
        return settings;
    }

    internal static EditionMode ResolveEdition(EditionMode configured)
    {
#if EDGEGRIP_LITE
        return EditionMode.Lite;
#elif EDGEGRIP_PRO
        return EditionMode.Pro;
#else
        return configured;
#endif
    }

    internal static AppSettings LoadFromFile(string filePath, bool syncAutostartFromRegistry = false)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                var defaults = CreateDefaults();
                if (syncAutostartFromRegistry)
                    defaults.LaunchAtStartup = IsLaunchAtStartupEnabled();
                return defaults;
            }

            string json = File.ReadAllText(filePath);
            AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
            {
                return CreateDefaults();
            }

            loaded.EditionMode = ResolveEdition(loaded.EditionMode);
            Sanitize(loaded);
            loaded.Clamp();
            // Keep LaunchAtStartup aligned with the actual registry key state if registry was modified externally.
            if (syncAutostartFromRegistry)
                loaded.LaunchAtStartup = IsLaunchAtStartupEnabled();
            return loaded;
        }
        catch
        {
            return CreateDefaults();
        }
    }

    public static void Save(AppSettings settings) =>
        SaveToFile(settings, SettingsFilePath);

    internal static void SaveToFile(AppSettings settings, string filePath) =>
        TryWriteSettings(settings, filePath, overwrite: true);

    internal static bool TryInitializeFirstRun(AppSettings settings, string filePath) =>
        !File.Exists(filePath) && TryWriteSettings(settings, filePath, overwrite: false);

    private static bool TryWriteSettings(AppSettings settings, string filePath, bool overwrite)
    {
        try
        {
            AppSettings toSave = settings.Clone();
            Sanitize(toSave);
            toSave.Clamp();

            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(toSave, JsonOptions));
                File.Move(tempPath, filePath, overwrite);
                return true;
            }
            finally
            {
                File.Delete(tempPath);
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool IsLaunchAtStartupEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            return key?.GetValue(AutostartValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetLaunchAtStartup(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                                     ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);
            if (key is null)
                return false;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                    return false;

                key.SetValue(AutostartValueName, $"\"{exePath}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AutostartValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Relaunches EdgeGrip elevated via UAC with --relaunch-wait so the new process cleanly waits
    /// for the current instance to release the single-instance mutex.
    /// </summary>
    public static bool RelaunchAsAdministrator()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--relaunch-wait",
                UseShellExecute = true,
                Verb = "runas"
            };
            Process? started = Process.Start(psi);
            return started is not null;
        }
        catch (Win32Exception)
        {
            // User declined UAC prompt or elevation failed.
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static AppSettings CreateDefaults()
    {
        var defaults = new AppSettings();
        defaults.Clamp();
        return defaults;
    }

    private static void Sanitize(AppSettings settings)
    {
        settings.ProcessBlacklist ??= new List<string>();
        settings.ProcessAllowlist ??= new List<string>();

        settings.ProcessBlacklist = NormalizeProcessList(settings.ProcessBlacklist);
        settings.ProcessAllowlist = NormalizeProcessList(settings.ProcessAllowlist);
    }

    internal static List<string> NormalizeProcessList(IEnumerable<string> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (string raw in items)
        {
            string cleaned = NormalizeProcessName(raw);
            if (!string.IsNullOrEmpty(cleaned) && seen.Add(cleaned))
            {
                result.Add(cleaned);
            }
        }

        return result;
    }

    internal static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();
        // Keep base filename if a full path was pasted
        int slashIdx = trimmed.LastIndexOfAny(['\\', '/']);
        if (slashIdx >= 0 && slashIdx < trimmed.Length - 1)
        {
            trimmed = trimmed[(slashIdx + 1)..];
        }

        return trimmed;
    }
}
