using Win11Docker.Settings;
using Win11Docker.Taskbar;

namespace Win11Docker.UI;

/// <summary>Settings window. Every change is reported immediately so the taskbar updates live.</summary>
internal sealed class SettingsForm : Form
{
    private AppSettings _settings;

    // Appearance tab
    private readonly ComboBox _situation = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Anchor = AnchorStyles.Left };
    private readonly CheckBox _ownLook = new() { Text = "Give the taskbar its own look in this situation", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    private readonly ComboBox _fill = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Anchor = AnchorStyles.Left };
    private readonly Button _colour = new() { Width = 120, Height = 26, Anchor = AnchorStyles.Left, FlatStyle = FlatStyle.Flat };
    private readonly TrackBar _opacity = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Width = 220, Height = 28, Anchor = AnchorStyles.Left };
    private readonly Label _opacityValue = new() { AutoSize = true, Anchor = AnchorStyles.Left, MinimumSize = new Size(44, 0) };
    private readonly CheckBox _line = new() { Text = "Show the thin line along the top of the taskbar", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    private bool _loading;

    private static readonly (TaskbarSituation Situation, string Name)[] Situations =
    {
        (TaskbarSituation.Desktop, "Normally (nothing below applies)"),
        (TaskbarSituation.VisibleWindow, "A window is open"),
        (TaskbarSituation.MaximisedWindow, "A window is maximised"),
        (TaskbarSituation.StartOpen, "Start is open"),
        (TaskbarSituation.SearchOpen, "Search is open"),
        (TaskbarSituation.TaskViewOpen, "Task View is open"),
    };

    private static readonly (TaskbarFill Fill, string Name)[] Fills =
    {
        (TaskbarFill.Normal, "Windows default"),
        (TaskbarFill.Opaque, "Solid colour"),
        (TaskbarFill.Clear, "See-through colour"),
    };

    public event Action<AppSettings>? SettingsChanged;

    public SettingsForm(AppSettings settings)
    {
        _settings = settings;

        Text = "Win11 Docker settings";
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var shape = BuildShapeTab(settings);
        var appearance = BuildAppearanceTab();

        var tabs = new TabControl();
        var shapePage = new TabPage("Shape") { Padding = new Padding(10) };
        var appearancePage = new TabPage("Appearance") { Padding = new Padding(10) };
        shapePage.Controls.Add(shape);
        appearancePage.Controls.Add(appearance);
        tabs.TabPages.Add(shapePage);
        tabs.TabPages.Add(appearancePage);

        // Tab pages do not size themselves: make room for the larger of the two.
        var a = shape.GetPreferredSize(Size.Empty);
        var b = appearance.GetPreferredSize(Size.Empty);
        var content = new Size(Math.Max(a.Width, b.Width), Math.Max(a.Height, b.Height));
        tabs.Size = new Size(content.Width + 30, content.Height + 50);

        var close = new Button { Text = "Close", AutoSize = true, Margin = new Padding(3, 10, 0, 0), Anchor = AnchorStyles.Right };
        close.Click += (_, _) => Close();
        AcceptButton = close;
        CancelButton = close;

        var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        root.Controls.Add(tabs, 0, 0);
        root.Controls.Add(close, 0, 1);
        Controls.Add(root);

        LoadSituation();
    }

    // ---------------------------------------------------------------- Shape tab

    private TableLayoutPanel BuildShapeTab(AppSettings settings)
    {
        var table = NewTable();
        AddSlider(table, "Corner radius", 0, 24, settings.CornerRadius, v => _settings with { CornerRadius = v });
        AddSlider(table, "Top margin", 0, 12, settings.MarginTop, v => _settings with { MarginTop = v });
        AddSlider(table, "Bottom margin", 0, 12, settings.MarginBottom, v => _settings with { MarginBottom = v });
        AddSlider(table, "Padding around icons", 0, 30, settings.PaddingX, v => _settings with { PaddingX = v });
        AddSlider(table, "Margin at screen edges", 0, 30, settings.EdgeMargin, v => _settings with { EdgeMargin = v });

        AddCheck(table, "Separate pill for the system tray", settings.SeparateTray,
                 v => _settings with { SeparateTray = v });
        AddCheck(table, "When the taskbar auto-hides, reveal each pill on its own", settings.SeparateReveal,
                 v => _settings with { SeparateReveal = v });
        AddCheck(table, "Fill the whole taskbar while a window is maximised", settings.FillOnMaximise,
                 v => _settings with { FillOnMaximise = v });
        return table;
    }

    private static TableLayoutPanel NewTable()
    {
        var table = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };
        for (int i = 0; i < 3; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return table;
    }

    private void AddSlider(TableLayoutPanel table, string label, int min, int max, int value, Func<int, AppSettings> update)
    {
        int row = table.RowCount++;
        var slider = new TrackBar
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Clamp(value, min, max),
            TickStyle = TickStyle.None,
            AutoSize = false,
            Width = 220,
            Height = 28,
            Anchor = AnchorStyles.Left,
        };
        var number = new Label { Text = slider.Value + " px", AutoSize = true, Anchor = AnchorStyles.Left, MinimumSize = new Size(44, 0) };
        slider.ValueChanged += (_, _) =>
        {
            number.Text = slider.Value + " px";
            Report(update(slider.Value));
        };
        table.Controls.Add(Caption(label), 0, row);
        table.Controls.Add(slider, 1, row);
        table.Controls.Add(number, 2, row);
    }

    private void AddCheck(TableLayoutPanel table, string label, bool value, Func<bool, AppSettings> update)
    {
        int row = table.RowCount++;
        var check = new CheckBox { Text = label, Checked = value, AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        check.CheckedChanged += (_, _) => Report(update(check.Checked));
        table.Controls.Add(check, 0, row);
        table.SetColumnSpan(check, 3);
    }

    private static Label Caption(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 8) };

    // ---------------------------------------------------------------- Appearance tab

    private TableLayoutPanel BuildAppearanceTab()
    {
        var table = NewTable();

        foreach (var (_, name) in Situations) _situation.Items.Add(name);
        foreach (var (_, name) in Fills) _fill.Items.Add(name);
        _situation.SelectedIndex = 0;

        int row = table.RowCount++;
        table.Controls.Add(Caption("When"), 0, row);
        table.Controls.Add(_situation, 1, row);
        table.SetColumnSpan(_situation, 2);

        row = table.RowCount++;
        table.Controls.Add(_ownLook, 0, row);
        table.SetColumnSpan(_ownLook, 3);

        row = table.RowCount++;
        table.Controls.Add(Caption("Background"), 0, row);
        table.Controls.Add(_fill, 1, row);
        table.SetColumnSpan(_fill, 2);

        row = table.RowCount++;
        table.Controls.Add(Caption("Colour"), 0, row);
        table.Controls.Add(_colour, 1, row);

        row = table.RowCount++;
        table.Controls.Add(Caption("Opacity"), 0, row);
        table.Controls.Add(_opacity, 1, row);
        table.Controls.Add(_opacityValue, 2, row);

        row = table.RowCount++;
        table.Controls.Add(_line, 0, row);
        table.SetColumnSpan(_line, 3);

        row = table.RowCount++;
        var note = new Label
        {
            Text = "The first situation in the list that applies wins, from the bottom up: Task View, Search, " +
                   "Start, a maximised window, any open window, then the normal look.\n\n" +
                   "Changing the background loads a small Win11 Docker component into Windows Explorer. " +
                   "Exiting Win11 Docker puts Windows' own look back; restarting Explorer unloads it.",
            AutoSize = true,
            MaximumSize = new Size(400, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(3, 14, 3, 3),
        };
        table.Controls.Add(note, 0, row);
        table.SetColumnSpan(note, 3);

        _situation.SelectedIndexChanged += (_, _) => LoadSituation();
        _ownLook.CheckedChanged += (_, _) => LookChanged();
        _fill.SelectedIndexChanged += (_, _) => LookChanged();
        _opacity.ValueChanged += (_, _) => LookChanged();
        _line.CheckedChanged += (_, _) => LookChanged();
        _colour.Click += (_, _) => PickColour();
        return table;
    }

    private TaskbarSituation SelectedSituation => Situations[Math.Max(0, _situation.SelectedIndex)].Situation;

    private TaskbarLook LookFor(TaskbarSituation situation)
    {
        var a = _settings.Appearance;
        return situation switch
        {
            TaskbarSituation.VisibleWindow => a.VisibleWindow,
            TaskbarSituation.MaximisedWindow => a.MaximisedWindow,
            TaskbarSituation.StartOpen => a.StartOpen,
            TaskbarSituation.SearchOpen => a.SearchOpen,
            TaskbarSituation.TaskViewOpen => a.TaskViewOpen,
            _ => a.Desktop,
        };
    }

    private AppearanceSettings WithLook(TaskbarSituation situation, TaskbarLook look)
    {
        var a = _settings.Appearance;
        return situation switch
        {
            TaskbarSituation.VisibleWindow => a with { VisibleWindow = look },
            TaskbarSituation.MaximisedWindow => a with { MaximisedWindow = look },
            TaskbarSituation.StartOpen => a with { StartOpen = look },
            TaskbarSituation.SearchOpen => a with { SearchOpen = look },
            TaskbarSituation.TaskViewOpen => a with { TaskViewOpen = look },
            _ => a with { Desktop = look with { Enabled = true } },
        };
    }

    /// <summary>Shows the chosen situation's look in the controls.</summary>
    private void LoadSituation()
    {
        _loading = true;
        var situation = SelectedSituation;
        var look = LookFor(situation);
        bool isDesktop = situation == TaskbarSituation.Desktop;

        _ownLook.Visible = !isDesktop;
        _ownLook.Checked = isDesktop || look.Enabled;
        _fill.SelectedIndex = Array.FindIndex(Fills, f => f.Fill == look.Fill);
        _opacity.Value = Math.Clamp(look.Opacity, 0, 100);
        _line.Checked = look.ShowLine;
        ShowColour(look.Colour);
        _loading = false;
        UpdateEnabled();
    }

    private void UpdateEnabled()
    {
        bool on = SelectedSituation == TaskbarSituation.Desktop || _ownLook.Checked;
        var fill = Fills[Math.Max(0, _fill.SelectedIndex)].Fill;
        _fill.Enabled = on;
        _line.Enabled = on;
        _colour.Enabled = on && fill != TaskbarFill.Normal;
        _opacity.Enabled = on && fill == TaskbarFill.Clear;
        _opacityValue.Text = _opacity.Value + " %";
        _opacityValue.Enabled = _opacity.Enabled;
    }

    private void ShowColour(string colour)
    {
        uint rgb = TaskbarLook.ParseRgb(colour);
        var c = Color.FromArgb((int)(0xFF000000 | rgb));
        _colour.BackColor = c;
        _colour.ForeColor = c.GetBrightness() < 0.5f ? Color.White : Color.Black;
        _colour.Text = $"#{rgb:X6}";
        _colour.Tag = _colour.Text;
    }

    private void PickColour()
    {
        uint rgb = TaskbarLook.ParseRgb(_colour.Tag as string);
        using var dialog = new ColorDialog { FullOpen = true, AnyColor = true, Color = Color.FromArgb((int)(0xFF000000 | rgb)) };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ShowColour($"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}");
        LookChanged();
    }

    private void LookChanged()
    {
        UpdateEnabled();
        if (_loading) return;
        var situation = SelectedSituation;
        var look = LookFor(situation) with
        {
            Enabled = situation == TaskbarSituation.Desktop || _ownLook.Checked,
            Fill = Fills[Math.Max(0, _fill.SelectedIndex)].Fill,
            Colour = _colour.Tag as string ?? "#000000",
            Opacity = _opacity.Value,
            ShowLine = _line.Checked,
        };
        Report(_settings with { Appearance = WithLook(situation, look) });
    }

    private void Report(AppSettings settings)
    {
        _settings = settings;
        SettingsChanged?.Invoke(settings);
    }
}
