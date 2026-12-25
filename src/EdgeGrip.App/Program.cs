using System.Runtime.InteropServices;
using System.Windows.Forms;
using EdgeGrip.App.Overlay;
using EdgeGrip.App.Services;
using EdgeGrip.App.UI;
using EdgeGrip.Core;

namespace EdgeGrip.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\EdgeGrip_SingleInstance_Mutex";
    private static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    private static int _cleanupExecuted;
    private static ResizeCoordinator? _coordinator;
    private static HandleOverlayManager? _overlayHost;
    private static TrayAppContext? _trayContext;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--version"])
        {
            EditionMode edition = SettingsStore.ResolveEdition(EditionMode.Pro);
            Version? version = typeof(Program).Assembly.GetName().Version;
            Console.WriteLine($"{Strings.Product} {edition} {version?.ToString(3)} (.NET {Environment.Version})");
            return;
        }

        TrySetPerMonitorDpiV2();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool relaunchWait = args.Any(a => string.Equals(a, "--relaunch-wait", StringComparison.OrdinalIgnoreCase));

        Mutex? singleInstanceMutex = null;
        bool hasMutexOwnership = false;

        try
        {
            if (!TryAcquireSingleInstanceMutex(relaunchWait, out singleInstanceMutex, out hasMutexOwnership))
            {
                return;
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += OnThreadException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            Application.ApplicationExit += (_, _) => CleanupResources();

            AppSettings settings = SettingsStore.Load();
            _overlayHost = new HandleOverlayManager();
            _coordinator = new ResizeCoordinator(settings, _overlayHost);
            _coordinator.Start();
            bool firstRun = SettingsStore.TryInitializeFirstRun(settings, SettingsStore.SettingsFilePath);
            _trayContext = new TrayAppContext(_coordinator, _overlayHost, settings, firstRun);
            Application.Run(_trayContext);
        }
        finally
        {
            CleanupResources();

            if (singleInstanceMutex is not null)
            {
                if (hasMutexOwnership)
                {
                    try
                    {
                        singleInstanceMutex.ReleaseMutex();
                    }
                    catch
                    {
                        // Ignore release errors during shutdown.
                    }
                }
                singleInstanceMutex.Dispose();
            }
        }
    }

    private static bool TryAcquireSingleInstanceMutex(
        bool relaunchWait,
        out Mutex? mutex,
        out bool acquired)
    {
        mutex = null;
        acquired = false;

        int maxAttempts = relaunchWait ? 35 : 1; // Up to ~3.5s wait during admin relaunch handoff
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                mutex = new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, createdNew: out bool createdNew);
                if (createdNew)
                {
                    acquired = true;
                    return true;
                }

                // Mutex already exists; check whether it can be acquired (e.g., abandoned or just released by old instance).
                int waitMs = relaunchWait ? 100 : 0;
                try
                {
                    if (mutex.WaitOne(waitMs))
                    {
                        acquired = true;
                        return true;
                    }
                }
                catch (AbandonedMutexException)
                {
                    // Previous instance terminated unexpectedly; we now cleanly own the mutex.
                    acquired = true;
                    return true;
                }

                mutex.Dispose();
                mutex = null;

                if (!relaunchWait)
                {
                    return false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // An elevated instance in this session currently owns the mutex.
                if (!relaunchWait || attempt == maxAttempts - 1)
                {
                    return false;
                }
                Thread.Sleep(100);
            }
        }

        return false;
    }

    private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
    {
        CleanupResources();
        Application.Exit();
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        CleanupResources();
    }

    private static void CleanupResources()
    {
        if (Interlocked.Exchange(ref _cleanupExecuted, 1) != 0)
            return;

        try { _trayContext?.Dispose(); } catch { }
        try { _coordinator?.Dispose(); } catch { }
        try { _overlayHost?.Dispose(); } catch { }

        _trayContext = null;
        _coordinator = null;
        _overlayHost = null;
    }

    private static void TrySetPerMonitorDpiV2()
    {
        try
        {
            SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
            // Fallback handled by Application.SetHighDpiMode and app.manifest.
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(nint dpiContext);
}
