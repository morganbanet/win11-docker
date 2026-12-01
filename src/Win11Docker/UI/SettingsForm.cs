using Win11Docker.Settings;

namespace Win11Docker.UI;

/// <summary>Settings window. Every change is reported immediately so the taskbar updates live.</summary>
internal sealed class SettingsForm : Form
{
    private readonly TableLayoutPanel _table;
    private AppSettings _settings;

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
        Padding = new Padding(14);

        _table = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        AddSlider("Corner radius", 0, 24, settings.CornerRadius, v => _settings with { CornerRadius = v });
        AddSlider("Top margin", 0, 12, settings.MarginTop, v => _settings with { MarginTop = v });
        AddSlider("Bottom margin", 0, 12, settings.MarginBottom, v => _settings with { MarginBottom = v });
        AddSlider("Padding around icons", 0, 30, settings.PaddingX, v => _settings with { PaddingX = v });
        AddSlider("Margin at screen edges", 0, 30, settings.EdgeMargin, v => _settings with { EdgeMargin = v });

        AddCheck("Separate pill for the system tray", settings.SeparateTray,
                 v => _settings with { SeparateTray = v });
        AddCheck("When the taskbar auto-hides, reveal each pill on its own", settings.SeparateReveal,
                 v => _settings with { SeparateReveal = v });
        AddCheck("Fill the whole taskbar while a window is maximised", settings.FillOnMaximise,
                 v => _settings with { FillOnMaximise = v });

        var close = new Button { Text = "Close", AutoSize = true, Margin = new Padding(3, 12, 3, 3), Anchor = AnchorStyles.Right };
        close.Click += (_, _) => Close();
        int row = _table.RowCount++;
        _table.Controls.Add(close, 2, row);
        AcceptButton = close;
        CancelButton = close;

        Controls.Add(_table);
    }

    private void AddSlider(string label, int min, int max, int value, Func<int, AppSettings> update)
    {
        int row = _table.RowCount++;
        var caption = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 8) };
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
        _table.Controls.Add(caption, 0, row);
        _table.Controls.Add(slider, 1, row);
        _table.Controls.Add(number, 2, row);
    }

    private void AddCheck(string label, bool value, Func<bool, AppSettings> update)
    {
        int row = _table.RowCount++;
        var check = new CheckBox { Text = label, Checked = value, AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        check.CheckedChanged += (_, _) => Report(update(check.Checked));
        _table.Controls.Add(check, 0, row);
        _table.SetColumnSpan(check, 3);
    }

    private void Report(AppSettings settings)
    {
        _settings = settings;
        SettingsChanged?.Invoke(settings);
    }
}
