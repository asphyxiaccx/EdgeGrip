using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using EdgeGrip.App.Overlay;
using EdgeGrip.App.Services;
using EdgeGrip.Core;

namespace EdgeGrip.App.UI;

/// <summary>
/// System tray ApplicationContext managing the EdgeGrip notification icon, bilingual quick-action menu,
/// live settings synchronization, and deterministic shutdown/disposal.
/// </summary>
public sealed class TrayAppContext : ApplicationContext
{
    private readonly ResizeCoordinator _coordinator;
    private readonly IOverlayHost _overlayHost;
    private readonly bool _isAdmin;
    private readonly SynchronizationContext? _uiSyncContext;

    private readonly Icon _activeIcon;
    private readonly Icon _pausedIcon;
    private readonly Font _boldMenuFont;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;

    // Menu items kept as fields for live checkmark/state updates
    private readonly ToolStripMenuItem _statusHeaderItem;
    private readonly ToolStripMenuItem _togglePauseItem;
    private readonly ToolStripMenuItem _displayModeMenu;
    private readonly ToolStripMenuItem _modeSmartHoverItem;
    private readonly ToolStripMenuItem _modePersistentItem;
    private readonly ToolStripMenuItem _edgeBrakeItem;
    private readonly ToolStripMenuItem _modifierResizeItem;
    private readonly ToolStripMenuItem _modifierMoveItem;
    private readonly ToolStripMenuItem _blacklistForegroundItem;
    private readonly ToolStripMenuItem _openSettingsItem;
    private readonly ToolStripMenuItem _relaunchAdminItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly ToolStripMenuItem _upgradeItem = new();
    private readonly ToolStripMenuItem _exitItem;

    private AppSettings _settings;
    private SettingsForm? _settingsForm;
    private string? _pendingForegroundProcess;
    private bool _disposed;

    public TrayAppContext(ResizeCoordinator coordinator, IOverlayHost overlayHost, AppSettings initialSettings,
        bool showFirstRunTip = false)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _overlayHost = overlayHost ?? throw new ArgumentNullException(nameof(overlayHost));
        _settings = initialSettings.Clone();
        _settings.Clamp();
        _isAdmin = SettingsStore.IsRunningAsAdministrator();
        _uiSyncContext = SynchronizationContext.Current;

        Color accent = HandleOverlayManager.ReadWindowsAccentColor();
        _activeIcon = CreateTrayIcon(accent, isPaused: false);
        _pausedIcon = CreateTrayIcon(Color.FromArgb(140, 140, 140), isPaused: true);

        _contextMenu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true
        };
        _contextMenu.Opening += OnContextMenuOpening;
        _boldMenuFont = new Font(_contextMenu.Font, FontStyle.Bold);

        _statusHeaderItem = new ToolStripMenuItem
        {
            Enabled = false,
            Font = _boldMenuFont
        };

        _togglePauseItem = new ToolStripMenuItem()
        {
            ShortcutKeyDisplayString = Strings.PauseHotkey
        };
        _togglePauseItem.Click += (_, _) => _coordinator.TogglePaused();

        _displayModeMenu = new ToolStripMenuItem();
        _modeSmartHoverItem = new ToolStripMenuItem();
        _modeSmartHoverItem.Click += (_, _) => SetDisplayMode(HandleDisplayMode.SmartHover);
        _modePersistentItem = new ToolStripMenuItem();
        _modePersistentItem.Click += (_, _) => SetDisplayMode(HandleDisplayMode.PersistentCorners);
        _displayModeMenu.DropDownItems.AddRange([_modeSmartHoverItem, _modePersistentItem]);

        _edgeBrakeItem = new ToolStripMenuItem();
        _edgeBrakeItem.Click += (_, _) => UpdateAndPersist(s => s.EdgeBrakeEnabled = !s.EdgeBrakeEnabled);

        _modifierResizeItem = new ToolStripMenuItem();
        _modifierResizeItem.Click += (_, _) => UpdateAndPersist(s => s.ModifierResizeEnabled = !s.ModifierResizeEnabled);

        _modifierMoveItem = new ToolStripMenuItem();
        _modifierMoveItem.Click += (_, _) => UpdateAndPersist(s => s.ModifierMoveEnabled = !s.ModifierMoveEnabled);

        _blacklistForegroundItem = new ToolStripMenuItem();
        _blacklistForegroundItem.Click += OnBlacklistForegroundClick;

        _openSettingsItem = new ToolStripMenuItem()
        {
            Font = _boldMenuFont
        };
        _openSettingsItem.Click += (_, _) => OpenSettingsWindow();

        _relaunchAdminItem = new ToolStripMenuItem
        {
            Enabled = !_isAdmin
        };
        _relaunchAdminItem.Click += OnRelaunchAsAdminClick;

        _autostartItem = new ToolStripMenuItem();
        _autostartItem.Click += (_, _) =>
        {
            bool target = !_settings.LaunchAtStartup;
            if (SettingsStore.SetLaunchAtStartup(target))
            {
                UpdateAndPersist(s => s.LaunchAtStartup = target);
            }
            else
            {
                ShowAutostartWarning();
            }
        };

        _upgradeItem.Click += (_, _) => Strings.OpenUpgrade();
        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (_, _) => ExitApplication();

        _contextMenu.Items.AddRange(
        [
            _statusHeaderItem,
            new ToolStripSeparator(),
            _togglePauseItem,
            _displayModeMenu,
            new ToolStripSeparator(),
            _edgeBrakeItem,
            _modifierResizeItem,
            _modifierMoveItem,
            new ToolStripSeparator(),
            _blacklistForegroundItem,
            _openSettingsItem,
            _upgradeItem,
            new ToolStripSeparator(),
            _relaunchAdminItem,
            _autostartItem,
            new ToolStripSeparator(),
            _exitItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _activeIcon,
            ContextMenuStrip = _contextMenu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSettingsWindow();

        _coordinator.PausedChanged += OnCoordinatorPausedChanged;
        RefreshUiState();
        if (showFirstRunTip)
            Application.Idle += OnFirstRunIdle;
    }

    private void OnFirstRunIdle(object? sender, EventArgs e)
    {
        Application.Idle -= OnFirstRunIdle;
        var text = Strings.For(_settings.UiLanguage);
        string edition = Strings.EditionName(text, _settings.EditionMode);
        ShowBalloon(string.Format(text[TextId.FirstRunTitle], edition), Strings.FirstRunTip(_settings),
            ToolTipIcon.Info, timeoutMs: 5000);
    }

    private void OnCoordinatorPausedChanged(bool paused)
    {
        if (_disposed)
            return;

        if (_uiSyncContext is not null && SynchronizationContext.Current != _uiSyncContext)
        {
            _uiSyncContext.Post(_ => RefreshUiState(), null);
        }
        else
        {
            RefreshUiState();
        }
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_disposed)
            return;

        _pendingForegroundProcess = GetSafeExternalForegroundProcessName();
        RefreshUiState();
    }

    private void OnBlacklistForegroundClick(object? sender, EventArgs e)
    {
        string? proc = _pendingForegroundProcess;
        if (string.IsNullOrWhiteSpace(proc))
            return;

        UpdateAndPersist(s =>
        {
            if (!s.ProcessBlacklist.Any(p => string.Equals(p, proc, StringComparison.OrdinalIgnoreCase)))
            {
                s.ProcessBlacklist.Add(proc);
            }
        });

        var text = Strings.For(_settings.UiLanguage);
        ShowBalloon(Strings.Product, string.Format(text[TextId.AddedToBlocklist], proc), ToolTipIcon.Info);
    }

    private void OnRelaunchAsAdminClick(object? sender, EventArgs e)
    {
        if (_isAdmin)
            return;

        if (SettingsStore.RelaunchAsAdministrator())
        {
            ExitApplication();
        }
    }

    private void SetDisplayMode(HandleDisplayMode mode)
    {
        UpdateAndPersist(s => s.DisplayMode = mode);
    }

    private void UpdateAndPersist(Action<AppSettings> mutate)
    {
        AppSettings updated = _settings.Clone();
        mutate(updated);
        ApplySettings(updated);
    }

    private void ApplySettings(AppSettings updated)
    {
        updated.Clamp();
        _settings = updated.Clone();
        SettingsStore.Save(_settings);
        _coordinator.UpdateSettings(_settings.Clone());
        RefreshUiState();

        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.SyncFromSettings(_settings);
        }
    }

    private void OpenSettingsWindow()
    {
        if (_disposed)
            return;

        string? capturedExternalProcess = GetSafeExternalForegroundProcessName();

        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.UpdateCapturedForegroundProcess(capturedExternalProcess);
            _settingsForm.SyncFromSettings(_settings);
            if (_settingsForm.WindowState == FormWindowState.Minimized)
            {
                _settingsForm.WindowState = FormWindowState.Normal;
            }
            _settingsForm.Activate();
            _settingsForm.BringToFront();
            return;
        }

        _settingsForm = new SettingsForm(
            _settings,
            onSettingsChanged: OnSettingsFormChanged,
            getForegroundProcessName: GetSafeExternalForegroundProcessName,
            initialExternalProcess: capturedExternalProcess,
            isAdmin: _isAdmin, lastSkipped: () => _coordinator.LastSkipped);

        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    private void OnSettingsFormChanged(AppSettings updated)
    {
        if (_disposed)
            return;

        if (updated.LaunchAtStartup != _settings.LaunchAtStartup)
        {
            if (!SettingsStore.SetLaunchAtStartup(updated.LaunchAtStartup))
            {
                updated.LaunchAtStartup = SettingsStore.IsLaunchAtStartupEnabled();
                _settingsForm?.SyncFromSettings(updated);
                ShowAutostartWarning();
            }
        }

        updated.Clamp();
        _settings = updated.Clone();
        SettingsStore.Save(_settings);
        _coordinator.UpdateSettings(_settings.Clone());
        RefreshUiState();
    }

    private void RefreshUiState()
    {
        if (_disposed)
            return;

        var text = Strings.For(_settings.UiLanguage);
        bool paused = _coordinator.IsPaused;
        bool pro = _settings.SupportsModifierShortcuts;
        string edition = Strings.EditionName(text, _settings.EditionMode);
        string status = text[paused ? TextId.StatusPaused : TextId.StatusActive];
        string adminBadge = _isAdmin ? text[TextId.AdminSuffix] : string.Empty;

        _statusHeaderItem.Text = $"{edition} · {status}{adminBadge}";
        _togglePauseItem.Text = text[paused ? TextId.Resume : TextId.Pause];
        _togglePauseItem.Checked = !paused;
        _displayModeMenu.Text = text[TextId.DisplayMode];
        _modeSmartHoverItem.Text = text[TextId.SmartHover];
        _modeSmartHoverItem.Checked = _settings.DisplayMode == HandleDisplayMode.SmartHover;
        _modePersistentItem.Text = text[TextId.PersistentCorners];
        _modePersistentItem.Checked = _settings.DisplayMode == HandleDisplayMode.PersistentCorners;

        _edgeBrakeItem.Text = text[TextId.EdgeBrake];
        _edgeBrakeItem.Checked = _settings.EdgeBrakeEnabled;
        _modifierResizeItem.Text = text[pro ? TextId.ResizeShortcut : TextId.ProResizeShortcut];
        _modifierResizeItem.Enabled = pro;
        _modifierResizeItem.Checked = pro && _settings.ModifierResizeEnabled;
        _modifierMoveItem.Text = text[pro ? TextId.MoveShortcut : TextId.ProMoveShortcut];
        _modifierMoveItem.Enabled = pro;
        _modifierMoveItem.Checked = pro && _settings.ModifierMoveEnabled;

        string? foreground = _pendingForegroundProcess;
        bool isBlocked = foreground is not null && _settings.ProcessBlacklist.Contains(foreground, StringComparer.OrdinalIgnoreCase);
        _blacklistForegroundItem.Text = foreground is null ? text[TextId.NoAppToBlock]
            : string.Format(text[isBlocked ? TextId.AlreadyBlocked : TextId.BlockForeground], foreground);
        if (!pro)
        {
            _modePersistentItem.Text += " [Pro]";
            _edgeBrakeItem.Text += " [Pro]";
            _blacklistForegroundItem.Text += " [Pro]";
        }
        _modePersistentItem.Enabled = _edgeBrakeItem.Enabled = pro;
        _upgradeItem.Text = text[TextId.Upgrade];
        _upgradeItem.Visible = !pro;
        _blacklistForegroundItem.Enabled = pro && foreground is not null && !isBlocked;
        _openSettingsItem.Text = text[TextId.OpenSettings];
        _relaunchAdminItem.Text = text[_isAdmin ? TextId.CurrentAdmin : TextId.RestartAdmin];
        _autostartItem.Text = text[TextId.LaunchAtStartup];
        _autostartItem.Checked = _settings.LaunchAtStartup;
        _exitItem.Text = text[TextId.Exit];

        _notifyIcon.Icon = paused ? _pausedIcon : _activeIcon;
        _notifyIcon.Text = $"{edition} - {status}{adminBadge}";
    }

    private string? GetSafeExternalForegroundProcessName()
    {
        try
        {
            string? proc = _coordinator.GetCurrentForegroundProcessName();
            if (string.IsNullOrWhiteSpace(proc))
                return null;

            string cleaned = SettingsStore.NormalizeProcessName(proc);
            if (string.Equals(cleaned, "EdgeGrip.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleaned, "EdgeGrip.App.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleaned, "EdgeGrip", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleaned, "EdgeGrip.App", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return cleaned;
        }
        catch
        {
            return null;
        }
    }

    private void ShowAutostartWarning() =>
        ShowBalloon(Strings.Product, Strings.For(_settings.UiLanguage)[TextId.AutostartFailed], ToolTipIcon.Warning);

    private void ShowBalloon(string title, string text, ToolTipIcon icon, int timeoutMs = 2000)
    {
        if (_disposed)
            return;

        try
        {
            _notifyIcon.ShowBalloonTip(timeoutMs, title, text, icon);
        }
        catch
        {
            // Ignore balloon failures if tray is unavailable.
        }
    }

    private void ExitApplication()
    {
        Dispose();
        ExitThread();
    }

    /// <summary>
    /// Programmatically draws a crisp Windows 11 corner-grip tray icon and safely frees the native HICON.
    /// </summary>
    private static Icon CreateTrayIcon(Color accent, bool isPaused)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // Subtle inner window frame
            using (var framePen = new Pen(Color.FromArgb(isPaused ? 120 : 190, 235, 240, 248), 1.8f))
            {
                DrawRoundedRect(g, framePen, new RectangleF(7.5f, 7.5f, 17f, 17f), 3.0f);
            }

            // Four bold Fluent corner brackets
            using (var cornerPen = new Pen(accent, 3.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            })
            {
                const float o = 3.5f;
                const float len = 7.5f;

                // Top-Left
                g.DrawLines(cornerPen, [new PointF(o, o + len), new PointF(o, o), new PointF(o + len, o)]);
                // Top-Right
                g.DrawLines(cornerPen, [new PointF(size - o - len, o), new PointF(size - o, o), new PointF(size - o, o + len)]);
                // Bottom-Right
                g.DrawLines(cornerPen, [new PointF(size - o, size - o - len), new PointF(size - o, size - o), new PointF(size - o - len, size - o)]);
                // Bottom-Left
                g.DrawLines(cornerPen, [new PointF(o + len, size - o), new PointF(o, size - o), new PointF(o, size - o - len)]);
            }

            if (isPaused)
            {
                // Draw crisp pause bars in the center
                using var pausePen = new Pen(Color.FromArgb(230, 240, 240, 240), 2.6f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawLine(pausePen, 13.5f, 12f, 13.5f, 20f);
                g.DrawLine(pausePen, 18.5f, 12f, 18.5f, 20f);
            }
        }

        nint hIcon = bmp.GetHicon();
        try
        {
            using var wrapped = Icon.FromHandle(hIcon);
            return (Icon)wrapped.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static void DrawRoundedRect(Graphics g, Pen pen, RectangleF rect, float radius)
    {
        using var path = new GraphicsPath();
        float d = radius * 2f;
        path.AddArc(rect.Left, rect.Top, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        g.DrawPath(pen, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        _disposed = true;

        if (disposing)
        {
            Application.Idle -= OnFirstRunIdle;
            _coordinator.PausedChanged -= OnCoordinatorPausedChanged;

            if (_settingsForm is { IsDisposed: false })
            {
                _settingsForm.Close();
                _settingsForm.Dispose();
                _settingsForm = null;
            }

            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _contextMenu.Dispose();
            _boldMenuFont.Dispose();
            _activeIcon.Dispose();
            _pausedIcon.Dispose();

            _coordinator.Dispose();
            _overlayHost.Dispose();
        }

        base.Dispose(disposing);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);
}
