using System.Drawing;
using System.Windows.Forms;
using EdgeGrip.Core;

namespace EdgeGrip.App.UI;

/// <summary>
/// High-DPI bilingual settings dialog for EdgeGrip.
/// Every change persists and applies live immediately via the provided callback.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly Action<AppSettings> _onSettingsChanged;
    private readonly Func<string?> _getForegroundProcessName;
    private readonly bool _isAdmin;
    private readonly Func<string?> _lastSkipped;
    private readonly List<Action<IReadOnlyDictionary<TextId, string>>> _localize = new();
    private IReadOnlyDictionary<TextId, string>? _text;
    private Font? _baseFont;
    private Font? _valueBoldFont;
    private ComboBox _languageCombo = null!;
    private Label _editionLabel = null!;
    private Label _guideLabel = null!;
    private AppSettings _settings;
    private string? _capturedExternalProcess;
    private bool _isLoading;

    // Tab 1: Handle & Feel
    private ComboBox _displayModeCombo = null!;
    private TrackBar _outwardHaloTrack = null!;
    private Label _outwardHaloValue = null!;
    private TrackBar _exitCushionTrack = null!;
    private Label _exitCushionValue = null!;
    private CheckBox _edgeBrakeCheck = null!;
    private TrackBar _edgeBrakeStrengthTrack = null!;
    private Label _edgeBrakeStrengthValue = null!;
    private TrackBar _handleOpacityTrack = null!;
    private Label _handleOpacityValue = null!;
    private TrackBar _ambientOpacityTrack = null!;
    private Label _ambientOpacityValue = null!;
    private CheckBox _launchAtStartupCheck = null!;

    // Tab 2: Shortcuts & Interaction
    private CheckBox _modifierResizeCheck = null!;
    private ComboBox _modifierKeyCombo = null!;
    private CheckBox _modifierMoveCheck = null!;
    private CheckBox _raiseOnModifierDragCheck = null!;

    // Tab 3: Process Blacklist & Allowlist
    private ListBox _blacklistBox = null!;
    private TextBox _blacklistInput = null!;
    private ListBox _allowlistBox = null!;
    private TextBox _allowlistInput = null!;

    public SettingsForm(
        AppSettings currentSettings,
        Action<AppSettings> onSettingsChanged,
        Func<string?> getForegroundProcessName,
        string? initialExternalProcess,
        bool isAdmin, Func<string?>? lastSkipped = null)
    {
        _settings = currentSettings.Clone();
        _settings.Clamp();
        _onSettingsChanged = onSettingsChanged ?? throw new ArgumentNullException(nameof(onSettingsChanged));
        _getForegroundProcessName = getForegroundProcessName ?? throw new ArgumentNullException(nameof(getForegroundProcessName));
        _capturedExternalProcess = initialExternalProcess;

        _isAdmin = isAdmin;
        _lastSkipped = lastSkipped ?? (() => null);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        ShowInTaskbar = true;
        ClientSize = new Size(630, 500);
        BackColor = SystemColors.Window;

        BuildLayout();
        SyncFromSettings(_settings);
    }

    public void UpdateCapturedForegroundProcess(string? processName)
    {
        if (!string.IsNullOrWhiteSpace(processName))
        {
            _capturedExternalProcess = processName;
        }
    }

    public void SyncFromSettings(AppSettings settings)
    {
        if (IsDisposed)
            return;

        _isLoading = true;
        try
        {
            _settings = settings.Clone();
            _settings.Clamp();
            ApplyLanguage();
            _languageCombo.SelectedIndex = (int)_settings.UiLanguage;

            _displayModeCombo.SelectedIndex = _settings.DisplayMode == HandleDisplayMode.PersistentCorners ? 1 : 0;

            _outwardHaloTrack.Value = Math.Clamp(_settings.OutwardHaloDp, _outwardHaloTrack.Minimum, _outwardHaloTrack.Maximum);
            _exitCushionTrack.Value = Math.Clamp(_settings.ExitCushionDp, _exitCushionTrack.Minimum, _exitCushionTrack.Maximum);

            _edgeBrakeCheck.Checked = _settings.EdgeBrakeEnabled;
            _edgeBrakeStrengthTrack.Value = Math.Clamp((int)Math.Round(_settings.EdgeBrakeStrength * 100.0), _edgeBrakeStrengthTrack.Minimum, _edgeBrakeStrengthTrack.Maximum);
            _edgeBrakeStrengthTrack.Enabled = _settings.EdgeBrakeEnabled;

            _handleOpacityTrack.Value = Math.Clamp((int)Math.Round(_settings.HandleOpacity * 100.0), _handleOpacityTrack.Minimum, _handleOpacityTrack.Maximum);
            _ambientOpacityTrack.Value = Math.Clamp((int)Math.Round(_settings.AmbientCornerOpacity * 100.0), _ambientOpacityTrack.Minimum, _ambientOpacityTrack.Maximum);
            _launchAtStartupCheck.Checked = _settings.LaunchAtStartup;

            _modifierResizeCheck.Checked = _settings.SupportsModifierShortcuts && _settings.ModifierResizeEnabled;
            _modifierKeyCombo.SelectedIndex = ModifierTriggerToIndex(_settings.ModifierKey);
            _modifierMoveCheck.Checked = _settings.SupportsModifierShortcuts && _settings.ModifierMoveEnabled;
            _raiseOnModifierDragCheck.Checked = _settings.SupportsModifierShortcuts && _settings.RaiseWindowOnModifierDrag;
            UpdateEditionAndGuide();

            UpdateModifierControlsEnabled();
            UpdateSliderLabels();

            PopulateListBox(_blacklistBox, _settings.ProcessBlacklist);
            PopulateListBox(_allowlistBox, _settings.ProcessAllowlist);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var languageBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
        languageBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        languageBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        languageBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _languageCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 155 };
        BindItems(_languageCombo, TextId.LanguageAuto, TextId.LanguageEnglish, TextId.LanguageChinese);
        _languageCombo.SelectedIndexChanged += (_, _) => OnLanguageChanged();
        _editionLabel = new Label { AutoSize = true, Anchor = AnchorStyles.Right };
        languageBar.Controls.Add(CreateRowLabel(TextId.Language), 0, 0);
        languageBar.Controls.Add(_languageCombo, 1, 0);
        var editionActions = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
        var upgrade = new Button { AutoSize = true, Visible = !_settings.SupportsModifierShortcuts };
        BindText(upgrade, TextId.Upgrade);
        upgrade.Click += (_, _) => Strings.OpenUpgrade();
        editionActions.Controls.Add(_editionLabel);
        editionActions.Controls.Add(upgrade);
        languageBar.Controls.Add(editionActions, 2, 0);

        var tabs = new TabControl
        {
            Dock = DockStyle.Fill
        };

        tabs.TabPages.Add(BuildGeneralTab());
        tabs.TabPages.Add(BuildShortcutsTab());
        tabs.TabPages.Add(BuildListsTab());

        var bottomBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true,
            Padding = new Padding(0, 10, 0, 0)
        };
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var resetButton = new Button
        {
            AutoSize = true,
            MinimumSize = new Size(96, 32),
            Padding = new Padding(8, 3, 8, 3)
        };
        BindText(resetButton, TextId.Reset);
        resetButton.Click += OnResetDefaultsClick;

        var statusHint = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleCenter
        };

        BindText(statusHint, TextId.SavedAutomatically);
        var closeButton = new Button
        {
            AutoSize = true,
            MinimumSize = new Size(88, 32),
            Padding = new Padding(8, 3, 8, 3)
        };
        BindText(closeButton, TextId.Close);
        closeButton.Click += (_, _) => Close();

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var copy = new Button { AutoSize = true, MinimumSize = new Size(90, 32) };
        BindText(copy, TextId.CopyDiagnostics);
        copy.Click += (_, _) =>
        {
            try
            {
                var displays = Screen.AllScreens.Select(screen =>
                {
                    var bounds = screen.Bounds;
                    var monitor = Native.Win32Native.MonitorFromPoint(new Native.Win32Native.POINT
                        { X = bounds.Left + bounds.Width / 2, Y = bounds.Top + bounds.Height / 2 },
                        Native.Win32Native.MONITOR_DEFAULTTONEAREST);
                    int dpi = Native.Win32Native.GetDpiForMonitor(monitor, Native.Win32Native.MDT_EFFECTIVE_DPI, out uint x, out _) == 0 ? (int)x : 0;
                    return new DisplayMetrics(bounds.Width, bounds.Height, dpi);
                });
                Clipboard.SetText(DiagnosticsReport.Build(typeof(SettingsForm).Assembly.GetName().Version!,
                    Environment.Version, Environment.OSVersion.Version.Build, _settings, displays, _lastSkipped()));
                statusHint.Text = _text![TextId.DiagnosticsCopied];
            }
            catch (System.Runtime.InteropServices.ExternalException) { statusHint.Text = _text![TextId.ClipboardBusy]; }
        };
        actions.Controls.Add(resetButton);
        actions.Controls.Add(copy);
        bottomBar.Controls.Add(actions, 0, 0);
        bottomBar.Controls.Add(statusHint, 1, 0);
        bottomBar.Controls.Add(closeButton, 2, 0);

        root.Controls.Add(languageBar, 0, 0);
        root.Controls.Add(tabs, 0, 1);
        root.Controls.Add(bottomBar, 0, 2);

        Controls.Add(root);
        CancelButton = closeButton;
    }

    private TabPage BuildGeneralTab()
    {
        var page = new TabPage
        {
            Padding = new Padding(12),
            BackColor = SystemColors.Window
        };
        BindText(page, TextId.HandlesTab);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 8,
            AutoScroll = true
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68f));

        // Row 0: Display Mode
        grid.Controls.Add(CreateRowLabel(TextId.DisplayMode), 0, 0);
        _displayModeCombo = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        BindItems(_displayModeCombo, TextId.SmartHoverOption, TextId.PersistentCornersOption);
        _displayModeCombo.SelectedIndexChanged += (_, _) => CommitSettings();
        grid.Controls.Add(_displayModeCombo, 1, 0);
        grid.SetColumnSpan(_displayModeCombo, 2);

        // Row 1: Outward Halo Width (6 - 28 dp)
        (_outwardHaloTrack, _outwardHaloValue) = AddSliderRow(
            grid, row: 1, title: TextId.OutwardHalo, min: 6, max: 28, tickFreq: 2);

        // Row 2: Exit Cushion (0 - 24 dp)
        (_exitCushionTrack, _exitCushionValue) = AddSliderRow(
            grid, row: 2, title: TextId.ExitCushion, min: 0, max: 24, tickFreq: 2);

        // Row 3: Enable Edge Brake checkbox
        _edgeBrakeCheck = new CheckBox
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 8, 3, 2)
        };
        BindText(_edgeBrakeCheck, TextId.EnableEdgeBrake);
        _edgeBrakeCheck.CheckedChanged += (_, _) =>
        {
            _edgeBrakeStrengthTrack.Enabled = _edgeBrakeCheck.Checked;
            CommitSettings();
        };
        grid.Controls.Add(_edgeBrakeCheck, 0, 3);
        grid.SetColumnSpan(_edgeBrakeCheck, 3);

        // Row 4: Edge Brake Strength (0 - 70%)
        (_edgeBrakeStrengthTrack, _edgeBrakeStrengthValue) = AddSliderRow(
            grid, row: 4, title: TextId.BrakeStrength, min: 0, max: 70, tickFreq: 10);

        // Row 5: Handle Opacity (30 - 100%)
        (_handleOpacityTrack, _handleOpacityValue) = AddSliderRow(
            grid, row: 5, title: TextId.HandleOpacity, min: 30, max: 100, tickFreq: 10);

        // Row 6: Ambient Corner Opacity (10 - 80%)
        (_ambientOpacityTrack, _ambientOpacityValue) = AddSliderRow(
            grid, row: 6, title: TextId.AmbientOpacity, min: 10, max: 80, tickFreq: 10);

        // Row 7: Launch at Startup
        _launchAtStartupCheck = new CheckBox
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 10, 3, 4)
        };
        BindText(_launchAtStartupCheck, TextId.LaunchAtStartup);
        _launchAtStartupCheck.CheckedChanged += (_, _) => CommitSettings();
        grid.Controls.Add(_launchAtStartupCheck, 0, 7);
        grid.SetColumnSpan(_launchAtStartupCheck, 3);

        page.Controls.Add(grid);
        return page;
    }

    private TabPage BuildShortcutsTab()
    {
        var page = new TabPage
        {
            Padding = new Padding(14),
            BackColor = SystemColors.Window
        };
        BindText(page, TextId.ShortcutsTab);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 5
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        // Row 0: Enable Modifier Resize
        _modifierResizeCheck = new CheckBox
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 4, 3, 8)
        };
        BindText(_modifierResizeCheck, TextId.ResizeShortcut);
        _modifierResizeCheck.CheckedChanged += (_, _) =>
        {
            UpdateModifierControlsEnabled();
            CommitSettings();
        };
        grid.Controls.Add(_modifierResizeCheck, 0, 0);
        grid.SetColumnSpan(_modifierResizeCheck, 2);

        // Row 1: Modifier Key Selector
        grid.Controls.Add(CreateRowLabel(TextId.ModifierKey), 0, 1);
        _modifierKeyCombo = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(3, 4, 3, 10)
        };
        BindItems(_modifierKeyCombo, TextId.AltOption, TextId.WinOption, TextId.CtrlAltOption,
            TextId.BackButtonOption, TextId.ForwardButtonOption);
        _modifierKeyCombo.SelectedIndexChanged += (_, _) => CommitSettings();
        grid.Controls.Add(_modifierKeyCombo, 1, 1);

        // Row 2: Enable Modifier Left-Drag Move
        _modifierMoveCheck = new CheckBox
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 3, 8)
        };
        BindText(_modifierMoveCheck, TextId.MoveShortcut);
        _modifierMoveCheck.CheckedChanged += (_, _) => CommitSettings();
        grid.Controls.Add(_modifierMoveCheck, 0, 2);
        grid.SetColumnSpan(_modifierMoveCheck, 2);

        // Row 3: Raise Window on Modifier Drag
        _raiseOnModifierDragCheck = new CheckBox
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 3, 12)
        };
        BindText(_raiseOnModifierDragCheck, TextId.RaiseWindow);
        _raiseOnModifierDragCheck.CheckedChanged += (_, _) => CommitSettings();
        grid.Controls.Add(_raiseOnModifierDragCheck, 0, 3);
        grid.SetColumnSpan(_raiseOnModifierDragCheck, 2);

        // Row 4: Usage guide box
        var guideGroup = new GroupBox
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10),
            Margin = new Padding(3, 8, 3, 4)
        };
        BindText(guideGroup, TextId.GuideTitle);
        _guideLabel = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.ControlDarkDark
        };
        guideGroup.Controls.Add(_guideLabel);
        grid.Controls.Add(guideGroup, 0, 4);
        grid.SetColumnSpan(guideGroup, 2);
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        page.Controls.Add(grid);
        return page;
    }

    private TabPage BuildListsTab()
    {
        var page = new TabPage
        {
            Padding = new Padding(10),
            BackColor = SystemColors.Window
        };
        BindText(page, TextId.ListsTab);

        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        var blacklistGroup = BuildProcessListGroup(
            title: TextId.Blocklist,
            placeholder: TextId.BlocklistExample,
            listBoxOut: out _blacklistBox,
            inputOut: out _blacklistInput,
            getTargetList: () => _settings.ProcessBlacklist);

        var allowlistGroup = BuildProcessListGroup(
            title: TextId.Allowlist,
            placeholder: TextId.AllowlistExample,
            listBoxOut: out _allowlistBox,
            inputOut: out _allowlistInput,
            getTargetList: () => _settings.ProcessAllowlist);

        split.Controls.Add(blacklistGroup, 0, 0);
        split.Controls.Add(allowlistGroup, 1, 0);

        split.Enabled = _settings.SupportsModifierShortcuts;
        page.Controls.Add(split);
        return page;
    }

    private GroupBox BuildProcessListGroup(
        TextId title,
        TextId placeholder,
        out ListBox listBoxOut,
        out TextBox inputOut,
        Func<List<string>> getTargetList)
    {
        var group = new GroupBox
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(8),
            Margin = new Padding(4)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        BindText(group, title);
        var input = new TextBox { Dock = DockStyle.Fill };
        _localize.Add(text => input.PlaceholderText = text[placeholder]);

        var addBtn = new Button
        {
            AutoSize = true,
            MinimumSize = new Size(60, 26)
        };
        BindText(addBtn, TextId.Add);

        var listBox = new ListBox
        {
            Dock = DockStyle.Fill,
            IntegralHeight = false
        };

        var addFgBtn = new Button
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            MinimumSize = new Size(0, 28)
        };
        BindText(addFgBtn, TextId.AddForeground);

        var removeBtn = new Button
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            MinimumSize = new Size(0, 28)
        };
        BindText(removeBtn, TextId.RemoveSelected);

        void AddProcess(string? rawName)
        {
            string cleaned = SettingsStore.NormalizeProcessName(rawName);
            if (string.IsNullOrEmpty(cleaned))
                return;

            List<string> list = getTargetList();
            if (!list.Any(p => string.Equals(p, cleaned, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(cleaned);
                PopulateListBox(listBox, list);
                CommitSettings();
            }
            input.Clear();
        }

        addBtn.Click += (_, _) => AddProcess(input.Text);
        input.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                AddProcess(input.Text);
            }
        };

        addFgBtn.Click += (_, _) =>
        {
            string? proc = _getForegroundProcessName() ?? _capturedExternalProcess;
            if (string.IsNullOrWhiteSpace(proc))
            {
                MessageBox.Show(
                    this,
                    _text![TextId.NoForeground],
                    Strings.Product,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            AddProcess(proc);
        };

        removeBtn.Click += (_, _) =>
        {
            if (listBox.SelectedItem is not string selected)
                return;

            List<string> list = getTargetList();
            list.RemoveAll(p => string.Equals(p, selected, StringComparison.OrdinalIgnoreCase));
            PopulateListBox(listBox, list);
            CommitSettings();
        };

        layout.Controls.Add(input, 0, 0);
        layout.Controls.Add(addBtn, 1, 0);
        layout.Controls.Add(listBox, 0, 1);
        layout.SetColumnSpan(listBox, 2);
        layout.Controls.Add(addFgBtn, 0, 2);
        layout.SetColumnSpan(addFgBtn, 2);
        layout.Controls.Add(removeBtn, 0, 3);
        layout.SetColumnSpan(removeBtn, 2);

        group.Controls.Add(layout);

        listBoxOut = listBox;
        inputOut = input;
        return group;
    }

    private (TrackBar Track, Label ValueLabel) AddSliderRow(
        TableLayoutPanel grid,
        int row,
        TextId title,
        int min,
        int max,
        int tickFreq)
    {
        grid.Controls.Add(CreateRowLabel(title), 0, row);

        var track = new TrackBar
        {
            Dock = DockStyle.Fill,
            Minimum = min,
            Maximum = max,
            TickFrequency = tickFreq,
            TickStyle = TickStyle.None,
            AutoSize = false,
            Height = 30,
            Margin = new Padding(3, 4, 3, 2)
        };

        var valueLabel = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = SystemColors.HotTrack
        };

        track.ValueChanged += (_, _) =>
        {
            UpdateSliderLabels();
            CommitSettings();
        };

        grid.Controls.Add(track, 1, row);
        grid.Controls.Add(valueLabel, 2, row);

        return (track, valueLabel);
    }

    private Label CreateRowLabel(TextId id)
    {
        var label = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(3, 4, 3, 2)
        };
        BindText(label, id);
        return label;
    }

    private void BindText(Control control, TextId id) =>
        _localize.Add(text => control.Text = text[id] + (!_settings.SupportsModifierShortcuts && id is (TextId.ListsTab or TextId.ShortcutsTab or TextId.EnableEdgeBrake or TextId.DisplayMode) ? " [Pro]" : ""));

    private void BindItems(ComboBox combo, params TextId[] ids) =>
        _localize.Add(text =>
        {
            combo.Items.Clear();
            combo.Items.AddRange(ids.Select(id => text[id]).ToArray());
        });

    private void ApplyLanguage()
    {
        var text = Strings.For(_settings.UiLanguage);
        if (ReferenceEquals(_text, text))
            return;

        var oldBase = _baseFont;
        var oldBold = _valueBoldFont;
        _text = text;
        var family = ReferenceEquals(text, Strings.Zh) ? "Microsoft YaHei UI" : "Segoe UI";
        _baseFont = new Font(family, 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        _valueBoldFont = new Font(_baseFont, FontStyle.Bold);

        SuspendLayout();
        try
        {
            Font = _baseFont;
            Text = text[_isAdmin ? TextId.SettingsAdmin : TextId.Settings];
            _languageCombo.AccessibleName = text[TextId.Language];
            foreach (var localize in _localize)
                localize(text);
            foreach (Label label in new[] { _outwardHaloValue, _exitCushionValue, _edgeBrakeStrengthValue,
                         _handleOpacityValue, _ambientOpacityValue })
                label.Font = _valueBoldFont;
        }
        finally
        {
            ResumeLayout();
            oldBold?.Dispose();
            oldBase?.Dispose();
        }
    }

    private void OnLanguageChanged()
    {
        if (_isLoading || _languageCombo.SelectedIndex < 0)
            return;

        _settings.UiLanguage = (UiLanguage)_languageCombo.SelectedIndex;
        SyncFromSettings(_settings);
        _onSettingsChanged(_settings.Clone());
    }

    private void UpdateEditionAndGuide()
    {
        var text = _text!;
        _editionLabel.Text = Strings.EditionName(text, _settings.EditionMode);
        string basics = string.Format(text[TextId.GuideBasic], Strings.PauseHotkey);
        _guideLabel.Text = basics + Environment.NewLine + Environment.NewLine
            + text[_settings.SupportsModifierShortcuts ? TextId.GuidePro : TextId.GuideLite];
    }

    private void UpdateSliderLabels()
    {
        _outwardHaloValue.Text = $"{_outwardHaloTrack.Value} dp";
        _exitCushionValue.Text = $"{_exitCushionTrack.Value} dp";
        _edgeBrakeStrengthValue.Text = $"{_edgeBrakeStrengthTrack.Value}%";
        _handleOpacityValue.Text = $"{_handleOpacityTrack.Value}%";
        _ambientOpacityValue.Text = $"{_ambientOpacityTrack.Value}%";
    }

    private void UpdateModifierControlsEnabled()
    {
        bool available = _settings.SupportsModifierShortcuts;
        _displayModeCombo.Enabled = _ambientOpacityTrack.Enabled = _edgeBrakeCheck.Enabled = available;
        _modifierResizeCheck.Enabled = available;
        _modifierMoveCheck.Enabled = available;
        bool anyModifierActive = available && (_modifierResizeCheck.Checked || _modifierMoveCheck.Checked);
        _modifierKeyCombo.Enabled = anyModifierActive;
        _raiseOnModifierDragCheck.Enabled = anyModifierActive;
    }

    private void CommitSettings()
    {
        if (_isLoading)
            return;

        _settings.DisplayMode = _displayModeCombo.SelectedIndex == 1
            ? HandleDisplayMode.PersistentCorners
            : HandleDisplayMode.SmartHover;

        _settings.OutwardHaloDp = _outwardHaloTrack.Value;
        _settings.ExitCushionDp = _exitCushionTrack.Value;
        _settings.EdgeBrakeEnabled = _edgeBrakeCheck.Checked;
        _settings.EdgeBrakeStrength = _edgeBrakeStrengthTrack.Value / 100.0;
        _settings.HandleOpacity = _handleOpacityTrack.Value / 100.0;
        _settings.AmbientCornerOpacity = _ambientOpacityTrack.Value / 100.0;
        _settings.LaunchAtStartup = _launchAtStartupCheck.Checked;

        if (_settings.SupportsModifierShortcuts)
        {
            _settings.ModifierResizeEnabled = _modifierResizeCheck.Checked;
            _settings.ModifierKey = IndexToModifierTrigger(_modifierKeyCombo.SelectedIndex);
            _settings.ModifierMoveEnabled = _modifierMoveCheck.Checked;
            _settings.RaiseWindowOnModifierDrag = _raiseOnModifierDragCheck.Checked;
        }

        UpdateModifierControlsEnabled();
        _settings.Clamp();
        _onSettingsChanged(_settings.Clone());
    }

    private void OnResetDefaultsClick(object? sender, EventArgs e)
    {
        var defaults = new AppSettings { UiLanguage = _settings.UiLanguage, EditionMode = _settings.EditionMode };
        defaults.Clamp();
        SyncFromSettings(defaults);
        _onSettingsChanged(defaults.Clone());
    }

    private static void PopulateListBox(ListBox box, IReadOnlyList<string> items)
    {
        box.BeginUpdate();
        try
        {
            box.Items.Clear();
            foreach (string item in items)
            {
                box.Items.Add(item);
            }
        }
        finally
        {
            box.EndUpdate();
        }
    }

    private static int ModifierTriggerToIndex(ModifierTrigger trigger) => trigger switch
    {
        ModifierTrigger.Alt => 0,
        ModifierTrigger.Win => 1,
        ModifierTrigger.CtrlAlt => 2,
        ModifierTrigger.XButton1 => 3,
        ModifierTrigger.XButton2 => 4,
        _ => 0
    };

    private static ModifierTrigger IndexToModifierTrigger(int index) => index switch
    {
        0 => ModifierTrigger.Alt,
        1 => ModifierTrigger.Win,
        2 => ModifierTrigger.CtrlAlt,
        3 => ModifierTrigger.XButton1,
        4 => ModifierTrigger.XButton2,
        _ => ModifierTrigger.Alt
    };

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _valueBoldFont?.Dispose();
            _baseFont?.Dispose();
        }
    }
}
