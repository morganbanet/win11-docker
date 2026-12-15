using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Win11Docker.Native;
using Win11Docker.Notifications;
using Win11Docker.Settings;
using Win11Docker.Taskbar;
using W = System.Windows;
using WC = System.Windows.Controls;
using WM = System.Windows.Media;
using WS = System.Windows.Shapes;

namespace Win11Docker.UI;

/// <summary>
/// The settings window: a dark "dock studio" with a live preview of the taskbar on the user's own
/// wallpaper, pill-shaped tabs and tiles. Every change is reported at once through
/// <see cref="SettingsChanged"/>, so the real taskbar updates live too.
/// </summary>
public partial class SettingsWindow : W.Window
{
    private AppSettings _settings;
    private string _page = "Shape";
    private Bitmap? _wallpaper;          // the taskbar monitor's wallpaper, as Windows draws it
    private BitmapSource? _previewImage;  // the part of it shown in the preview
    private double _previewScale = 1;     // preview pixels per screen pixel

    private WindowTheme? _iconTheme;      // the theme the icons were last drawn in
    private WC.Image? _aboutIcon;

    public event Action<AppSettings>? SettingsChanged;

    private static readonly string[] Palette =
        { "#000000", "#202020", "#2B2F3A", "#FFFFFF", "#A8D8FF", "#A6EBD3", "#FFD3B6", "#F6B7D2" };

    private static readonly (TaskbarSituation Situation, string Title, string Hint)[] Situations =
    {
        (TaskbarSituation.Desktop, "Normal", "Whenever nothing below applies"),
        (TaskbarSituation.VisibleWindow, "A window is open", "Any app window on the taskbar's screen"),
        (TaskbarSituation.MaximisedWindow, "A window is maximised", "An app fills the screen"),
        (TaskbarSituation.StartOpen, "Start is open", "While the Start menu shows"),
        (TaskbarSituation.SearchOpen, "Search is open", "While Windows Search shows"),
        (TaskbarSituation.TaskViewOpen, "Task View is open", "Task View, and Alt+Tab"),
    };

    private static readonly (TaskbarFill Fill, string Name)[] Fills =
    {
        (TaskbarFill.Normal, "Windows"),
        (TaskbarFill.Opaque, "Solid"),
        (TaskbarFill.Clear, "See-through"),
        (TaskbarFill.Blur, "Blur"),
    };

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        ApplyTheme();
        VersionText.Text = "v" + (typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "");
        Preview.SizeChanged += (_, _) =>
        {
            ClipPreview();
            RenderPreview(background: true);
        };
        SourceInitialized += (_, _) => ApplyFrame();
        StateChanged += (_, _) => OnStateChanged();
        Closed += (_, _) => _wallpaper?.Dispose();
        LoadWallpaper();
        TabShape.IsChecked = true;
    }

    // ------------------------------------------------------------------ window chrome and theme

    private void OnMinimise(object sender, W.RoutedEventArgs e) => WindowState = W.WindowState.Minimized;

    private void OnMaximise(object sender, W.RoutedEventArgs e) =>
        WindowState = WindowState == W.WindowState.Maximized ? W.WindowState.Normal : W.WindowState.Maximized;

    private void OnClose(object sender, W.RoutedEventArgs e) => Close();

    private static readonly W.Thickness RootMargin = new(26, 14, 26, 20);

    private void OnStateChanged()
    {
        bool maximised = WindowState == W.WindowState.Maximized;
        // A maximised window reaches past the screen by its (invisible) resize border.
        const double overhang = 8;
        Root.Margin = maximised
            ? new W.Thickness(RootMargin.Left + overhang, RootMargin.Top + overhang, RootMargin.Right + overhang, RootMargin.Bottom + overhang)
            : RootMargin;
        MaximiseGlyph.Text = maximised ? "" : "";
        MaximiseButton.ToolTip = maximised ? "Restore" : "Maximise";
        W.Automation.AutomationProperties.SetName(MaximiseButton, maximised ? "Restore" : "Maximise");
    }

    /// <summary>Puts the chosen theme's colours and corners into the window's resources.</summary>
    private void ApplyTheme()
    {
        SettingsTheme.Apply(Resources, _settings.SettingsTheme, _settings.SettingsRoundedCorners);
        if (_iconTheme != _settings.SettingsTheme)
        {
            // The icon wears the theme too: in the title bar, on the taskbar button and on the About page.
            _iconTheme = _settings.SettingsTheme;
            AppIcon.Source = IconSource(64);
            Icon = IconSource(32);
            if (_aboutIcon is not null) _aboutIcon.Source = IconSource(256);
        }
        ApplyToastShape();
        ClipPreview();
        ApplyFrame();
    }

    /// <summary>The little notification cards on the Notifications page follow that page's corners switch.</summary>
    private void ApplyToastShape()
    {
        bool round = !_settings.NotificationSquareCorners;
        Resources["RadiusToast"] = new W.CornerRadius(round ? 5 : 0);
        Resources["RadiusToastRing"] = new W.CornerRadius(round ? 9 : 0);
    }

    /// <summary>Windows draws the frame: rounded or square corners, a dark or light border.</summary>
    private void ApplyFrame()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        int corners = _settings.SettingsRoundedCorners ? Win32.DWMWCP_ROUND : Win32.DWMWCP_DONOTROUND;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
        int dark = SettingsTheme.IsDark(_settings.SettingsTheme) ? 1 : 0;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var edge = SettingsTheme.Colour(SettingsTheme.Edge(_settings.SettingsTheme));
        int colorref = edge.R | (edge.G << 8) | (edge.B << 16);
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_BORDER_COLOR, ref colorref, sizeof(int));
    }

    /// <summary>Keeps the wallpaper inside the preview's (rounded or square) frame.</summary>
    private void ClipPreview()
    {
        double w = Preview.ActualWidth, h = Preview.ActualHeight;
        if (w < 1 || h < 1) return;
        double r = _settings.SettingsRoundedCorners ? 15 : 0;
        Preview.Clip = new WM.RectangleGeometry(new W.Rect(0, 0, w, h), r, r);
    }

    private void OnTab(object sender, W.RoutedEventArgs e)
    {
        if (sender is WC.RadioButton { Tag: string tag })
        {
            _page = tag;
            Build();
        }
    }

    private void Report(AppSettings settings)
    {
        _settings = settings;
        SettingsChanged?.Invoke(settings);
        RenderPreview(background: false);
    }

    // ------------------------------------------------------------------ pages

    private void Build()
    {
        Page.Children.Clear();
        switch (_page)
        {
            case "Shape": BuildShape(); break;
            case "Look": BuildLook(); break;
            case "Behaviour": BuildBehaviour(); break;
            case "Notifications": BuildNotifications(); break;
            case "Theme": BuildTheme(); break;
            default: BuildAbout(); break;
        }
    }

    private void BuildShape()
    {
        var grid = Columns();
        grid.Children.Add(SliderTile("CORNERS", "Corner radius", "How round the pill ends are",
            0, 24, _settings.CornerRadius, "px", v => Report(_settings with { CornerRadius = v })));
        grid.Children.Add(SliderTile("SPACING", "Padding around icons", "Room inside each end of a pill",
            0, 30, _settings.PaddingX, "px", v => Report(_settings with { PaddingX = v })));
        grid.Children.Add(SliderTile("SPACING", "Top margin", "Gap above the pills",
            0, 12, _settings.MarginTop, "px", v => Report(_settings with { MarginTop = v })));
        grid.Children.Add(SliderTile("SPACING", "Bottom margin", "Gap below; 0 makes the screen edge clickable",
            0, 12, _settings.MarginBottom, "px", v => Report(_settings with { MarginBottom = v })));
        grid.Children.Add(SliderTile("EDGES", "Margin at screen edges", "Keeps edge pills off the screen side",
            0, 30, _settings.EdgeMargin, "px", v => Report(_settings with { EdgeMargin = v })));
        grid.Children.Add(SwitchTile("PILLS", "Separate tray pill", "Off joins everything into one long pill",
            _settings.SeparateTray, v => Report(_settings with { SeparateTray = v })));
        Page.Children.Add(grid);
    }

    private void BuildLook()
    {
        Page.Children.Add(SwitchTile("ICONS", "Black and white icons",
            "Every icon on the taskbar and in the tray, Start included, in every situation",
            _settings.Appearance.MonochromeIcons,
            v => Report(_settings with { Appearance = _settings.Appearance with { MonochromeIcons = v } })));
        Page.Children.Add(Note("Colour, see-through and blur for the inside of the pills. " +
                               "Each situation can have its own look, and the lowest one that applies wins."));
        foreach (var s in Situations) Page.Children.Add(SituationTile(s.Situation, s.Title, s.Hint));
        Page.Children.Add(Note("Changing the look or the icons loads a small Win11 Docker component into Windows " +
                               "Explorer; exiting Win11 Docker puts Windows' own look back. Blur shows your wallpaper " +
                               "blurred behind the taskbar, like frosted glass."));
    }

    private void BuildBehaviour()
    {
        var grid = Columns();
        grid.Children.Add(SwitchTile("POWER", "Win11 Docker is on", "Off shows the normal taskbar",
            _settings.Enabled, v => Report(_settings with { Enabled = v })));
        grid.Children.Add(SwitchTile("STARTUP", "Start with Windows", "Run when you sign in",
            Startup.IsEnabled(), v => Startup.Set(v)));
        grid.Children.Add(SwitchTile("TRAY", "Hide the tray until hovered", "It slides up when you point at its place",
            _settings.HideTrayUntilHover, v => Report(_settings with { HideTrayUntilHover = v })));
        grid.Children.Add(SwitchTile("AUTO-HIDE", "Reveal pills one at a time", "With Windows' taskbar auto-hide on",
            _settings.SeparateReveal, v => Report(_settings with { SeparateReveal = v })));
        grid.Children.Add(SwitchTile("MAXIMISED", "Full bar when maximised", "Pills spread out while a window is maximised",
            _settings.FillOnMaximise, v => Report(_settings with { FillOnMaximise = v })));
        Page.Children.Add(grid);
    }

    private static readonly (NotificationCorner Corner, string Name, string Motion, W.HorizontalAlignment H, W.VerticalAlignment V)[] Corners =
    {
        (NotificationCorner.TopLeft, "Top left", "Slides in from the left edge of the screen, and back out through it.",
            W.HorizontalAlignment.Left, W.VerticalAlignment.Top),
        (NotificationCorner.TopCenter, "Top centre", "Drops down from the top edge of the screen, and slides back up.",
            W.HorizontalAlignment.Center, W.VerticalAlignment.Top),
        (NotificationCorner.TopRight, "Top right", "Windows' own slide, in from the right and back out.",
            W.HorizontalAlignment.Right, W.VerticalAlignment.Top),
        (NotificationCorner.BottomLeft, "Bottom left", "Slides in from the left edge of the screen, and back out through it.",
            W.HorizontalAlignment.Left, W.VerticalAlignment.Bottom),
        (NotificationCorner.BottomRight, "Bottom right", "Where Windows puts them. Win11 Docker leaves them alone.",
            W.HorizontalAlignment.Right, W.VerticalAlignment.Bottom),
    };

    private void BuildNotifications()
    {
        // Where: a little screen with a notification card in each place they can go.
        var where = TileBorder();
        var stack = new WC.StackPanel();
        stack.Children.Add(Caps("POSITION"));
        stack.Children.Add(Heading("Where notifications pop up"));
        stack.Children.Add(Muted("Click a spot on the screen.", 12));

        var row = new WC.DockPanel { Margin = new W.Thickness(0, 14, 0, 0) };
        var screen = new WC.Grid { Width = 440, Height = 236, VerticalAlignment = W.VerticalAlignment.Top };
        var face = new WC.Border { BorderThickness = new W.Thickness(1) };
        face.SetResourceReference(WC.Border.CornerRadiusProperty, "RadiusScreen");
        face.SetResourceReference(WC.Border.BorderBrushProperty, "TileEdge");
        face.SetResourceReference(WC.Border.BackgroundProperty, "ScreenFace");
        if (ScreenSource() is { } wallpaper)
            face.Background = new WM.ImageBrush(wallpaper) { Stretch = WM.Stretch.UniformToFill };
        screen.Children.Add(face);
        // The taskbar along the bottom, for orientation.
        screen.Children.Add(new WC.Border
        {
            Height = 12, Width = 150, CornerRadius = new W.CornerRadius(_settings.CornerRadius > 0 ? 4 : 0),
            Background = Brush("#1F1F1F", 235), VerticalAlignment = W.VerticalAlignment.Bottom, Margin = new W.Thickness(0, 0, 0, 5),
        });

        var name = new WC.TextBlock { FontSize = 18, FontWeight = W.FontWeights.SemiBold };
        var motion = Muted("", 12.5);
        void Describe(NotificationCorner corner)
        {
            var c = Corners.FirstOrDefault(x => x.Corner == corner);
            name.Text = c.Name;
            motion.Text = c.Motion;
        }

        foreach (var (corner, label, _, h, v) in Corners)
        {
            var spot = new WC.RadioButton
            {
                GroupName = "corner", IsChecked = _settings.NotificationCorner == corner, ToolTip = label,
                Style = (W.Style)FindResource("Spot"), HorizontalAlignment = h, VerticalAlignment = v,
                Margin = new W.Thickness(14, 14, 14, v == W.VerticalAlignment.Bottom ? 24 : 14),
            };
            W.Automation.AutomationProperties.SetName(spot, "Notifications " + label);
            spot.Checked += (_, _) =>
            {
                Report(_settings with { NotificationCorner = corner });
                Describe(corner);
            };
            screen.Children.Add(spot);
        }
        WC.DockPanel.SetDock(screen, WC.Dock.Left);
        row.Children.Add(screen);

        var about = new WC.StackPanel { Margin = new W.Thickness(24, 6, 0, 0), VerticalAlignment = W.VerticalAlignment.Top };
        about.Children.Add(Caps("CHOSEN"));
        name.Margin = new W.Thickness(0, 4, 0, 0);
        about.Children.Add(name);
        about.Children.Add(motion);
        row.Children.Add(about);
        Describe(_settings.NotificationCorner);

        stack.Children.Add(row);
        where.Child = stack;
        Page.Children.Add(where);

        var grid = Columns();
        var sound = (WC.Border)SwitchTile("SOUND", "Play the Win11 Docker chime",
            "Instead of Windows' sound, whenever a notification pops up",
            _settings.NotificationSound, v => Report(_settings with { NotificationSound = v }));
        if (sound.Child is WC.DockPanel { Children.Count: > 1 } dock && dock.Children[1] is WC.StackPanel text)
        {
            var play = Ghost("Play it", PlayChime);
            play.HorizontalAlignment = W.HorizontalAlignment.Left;
            play.Margin = new W.Thickness(0, 10, 0, 0);
            text.Children.Add(play);
        }
        grid.Children.Add(sound);
        grid.Children.Add(SwitchTile("CORNERS", "Rounded corners",
            "Windows' rounded pop-ups. Off makes them square.",
            !_settings.NotificationSquareCorners, v =>
            {
                Report(_settings with { NotificationSquareCorners = !v });
                ApplyToastShape();
            }));
        Page.Children.Add(grid);

        Page.Children.Add(Note("With Do Not Disturb on, notifications go straight to the notification centre, without a " +
                               "sound. Square corners load a small Win11 Docker component into the Windows process that " +
                               "shows notifications. Exiting Win11 Docker puts Windows' own position, corners and sounds back."));
    }

    private void BuildTheme()
    {
        Page.Children.Add(Note("How this settings window looks. The taskbar keeps its own look, on the Look page."));

        var cards = Columns();
        foreach (var theme in SettingsTheme.All)
        {
            var card = new WC.RadioButton
            {
                GroupName = "theme", IsChecked = _settings.SettingsTheme == theme,
                Style = (W.Style)FindResource("Card"), Margin = new W.Thickness(0, 0, 10, 10),
                Content = ThemeCardContent(theme),
            };
            W.Automation.AutomationProperties.SetName(card, SettingsTheme.Name(theme) + " theme");
            card.Checked += (_, _) =>
            {
                if (_settings.SettingsTheme == theme) return;
                Report(_settings with { SettingsTheme = theme });
                ApplyTheme();
            };
            cards.Children.Add(card);
        }
        Page.Children.Add(cards);

        var shape = Columns();
        shape.Children.Add(SwitchTile("CORNERS", "Rounded corners",
            "The window, its tiles, tabs, buttons and switches. Off makes them all square.",
            _settings.SettingsRoundedCorners, v =>
            {
                Report(_settings with { SettingsRoundedCorners = v });
                ApplyTheme();
            }));
        Page.Children.Add(shape);
    }

    /// <summary>A theme's name, description and a small picture of a window in its colours.</summary>
    private W.UIElement ThemeCardContent(WindowTheme theme)
    {
        string[] c = SettingsTheme.Swatches(theme); // background, tile, accent from, accent to, text
        var stack = new WC.StackPanel();
        stack.Children.Add(Heading(SettingsTheme.Name(theme)));
        stack.Children.Add(Muted(SettingsTheme.Description(theme), 12));

        // The picture: a window with a tile, a switch and two lines of text.
        var window = new WC.Border { Height = 74, Margin = new W.Thickness(0, 12, 0, 0), Padding = new W.Thickness(10), Background = Brush(c[0]) };
        window.SetResourceReference(WC.Border.CornerRadiusProperty, "RadiusScreen");
        var tile = new WC.Border { Background = Brush(c[1]), Padding = new W.Thickness(10, 8, 10, 8) };
        tile.SetResourceReference(WC.Border.CornerRadiusProperty, "RadiusCard");
        var inside = new WC.DockPanel();
        var toggle = new WC.Border
        {
            Width = 30, Height = 16, VerticalAlignment = W.VerticalAlignment.Center,
            Background = new WM.LinearGradientBrush(SettingsTheme.Colour(c[2]), SettingsTheme.Colour(c[3]), 0),
        };
        toggle.SetResourceReference(WC.Border.CornerRadiusProperty, "RadiusKnob");
        WC.DockPanel.SetDock(toggle, WC.Dock.Right);
        inside.Children.Add(toggle);
        var lines = new WC.StackPanel { VerticalAlignment = W.VerticalAlignment.Center };
        lines.Children.Add(new WC.Border { Height = 6, Width = 90, HorizontalAlignment = W.HorizontalAlignment.Left, Background = Brush(c[4], 220), CornerRadius = new W.CornerRadius(3) });
        lines.Children.Add(new WC.Border { Height = 5, Width = 140, HorizontalAlignment = W.HorizontalAlignment.Left, Margin = new W.Thickness(0, 6, 0, 0), Background = Brush(c[4], 110), CornerRadius = new W.CornerRadius(2.5) });
        inside.Children.Add(lines);
        tile.Child = inside;
        window.Child = tile;
        stack.Children.Add(window);
        return stack;
    }

    private static void PlayChime() => NotificationSound.Play();

    private BitmapSource? _screenImage;

    /// <summary>The whole wallpaper, small, for the notifications page.</summary>
    private BitmapSource? ScreenSource()
    {
        if (_screenImage is not null || _wallpaper is null) return _screenImage;
        int w = 840, h = Math.Max(1, _wallpaper.Height * w / Math.Max(1, _wallpaper.Width));
        using var small = new Bitmap(w, h);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(_wallpaper, 0, 0, w, h);
        }
        return _screenImage = ToSource(small);
    }

    private void BuildAbout()
    {
        var hero = TileBorder();
        var row = new WC.StackPanel { Orientation = WC.Orientation.Horizontal };
        _aboutIcon = new WC.Image { Source = IconSource(256), Width = 84, Height = 84, Margin = new W.Thickness(0, 0, 20, 0) };
        row.Children.Add(_aboutIcon);
        var text = new WC.StackPanel { VerticalAlignment = W.VerticalAlignment.Center };
        text.Children.Add(new WC.TextBlock { Text = "Win11 Docker", FontSize = 24, FontWeight = W.FontWeights.Bold });
        text.Children.Add(Muted(VersionText.Text + " · your taskbar, as a dock", 13));
        var links = new WC.StackPanel { Orientation = WC.Orientation.Horizontal, Margin = new W.Thickness(0, 12, 0, 0) };
        links.Children.Add(Ghost("Project on GitHub", () => Open("https://github.com/morganbanet/win11-docker")));
        links.Children.Add(Ghost("Log folder", () => Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Win11Docker")), 8));
        text.Children.Add(links);
        row.Children.Add(text);
        hero.Child = row;
        Page.Children.Add(hero);

        Page.Children.Add(Note("If the taskbar ever looks wrong: run Win11Docker.exe --restore, or restart Windows Explorer " +
                               "from Task Manager. Either one puts Windows' normal taskbar back."));
    }

    // ------------------------------------------------------------------ look tiles

    private TaskbarLook LookFor(TaskbarSituation s) => s switch
    {
        TaskbarSituation.VisibleWindow => _settings.Appearance.VisibleWindow,
        TaskbarSituation.MaximisedWindow => _settings.Appearance.MaximisedWindow,
        TaskbarSituation.StartOpen => _settings.Appearance.StartOpen,
        TaskbarSituation.SearchOpen => _settings.Appearance.SearchOpen,
        TaskbarSituation.TaskViewOpen => _settings.Appearance.TaskViewOpen,
        _ => _settings.Appearance.Desktop,
    };

    private void SetLook(TaskbarSituation s, TaskbarLook look)
    {
        var a = _settings.Appearance;
        a = s switch
        {
            TaskbarSituation.VisibleWindow => a with { VisibleWindow = look },
            TaskbarSituation.MaximisedWindow => a with { MaximisedWindow = look },
            TaskbarSituation.StartOpen => a with { StartOpen = look },
            TaskbarSituation.SearchOpen => a with { SearchOpen = look },
            TaskbarSituation.TaskViewOpen => a with { TaskViewOpen = look },
            _ => a with { Desktop = look with { Enabled = true } },
        };
        Report(_settings with { Appearance = a });
    }

    private W.UIElement SituationTile(TaskbarSituation situation, string title, string hint)
    {
        bool normal = situation == TaskbarSituation.Desktop;
        var tile = TileBorder();
        var stack = new WC.StackPanel();
        tile.Child = stack;

        var head = new WC.DockPanel { LastChildFill = true };
        if (!normal)
        {
            var sw = Capsule(LookFor(situation).Enabled, on =>
            {
                SetLook(situation, LookFor(situation) with { Enabled = on });
                FillLookBody(stack, situation);
            });
            W.Automation.AutomationProperties.SetName(sw, title);
            WC.DockPanel.SetDock(sw, WC.Dock.Right);
            head.Children.Add(sw);
        }
        var names = new WC.StackPanel();
        names.Children.Add(new WC.TextBlock { Text = title, FontSize = 15, FontWeight = W.FontWeights.SemiBold });
        names.Children.Add(Muted(hint, 12));
        head.Children.Add(names);
        stack.Children.Add(head);

        FillLookBody(stack, situation);
        return tile;
    }

    /// <summary>The controls under a situation's title (rebuilt whenever its look changes kind).</summary>
    private void FillLookBody(WC.StackPanel stack, TaskbarSituation situation)
    {
        while (stack.Children.Count > 1) stack.Children.RemoveAt(1);
        var look = LookFor(situation);
        if (situation != TaskbarSituation.Desktop && !look.Enabled) return;

        // Kind of background, as a row of pills.
        var kinds = new WC.WrapPanel { Margin = new W.Thickness(0, 14, 0, 0) };
        string group = "fill-" + situation;
        foreach (var (fill, name) in Fills)
        {
            var seg = new WC.RadioButton
            {
                Content = name, GroupName = group, IsChecked = look.Fill == fill,
                Style = (W.Style)FindResource("Segment"),
            };
            W.Automation.AutomationProperties.SetName(seg, $"{situation} {name}");
            seg.Checked += (_, _) =>
            {
                if (LookFor(situation).Fill == fill) return;
                var next = LookFor(situation) with { Fill = fill };
                if (fill == TaskbarFill.Blur) next = next with { Opacity = 35, Colour = "#202020" };
                if (fill == TaskbarFill.Clear) next = next with { Opacity = 0 };
                SetLook(situation, next);
                FillLookBody(stack, situation);
            };
            kinds.Children.Add(seg);
        }
        stack.Children.Add(kinds);

        if (look.Fill != TaskbarFill.Normal)
        {
            stack.Children.Add(Labelled(look.Fill == TaskbarFill.Blur ? "TINT" : "COLOUR", Swatches(situation, stack)));
            if (look.Fill is TaskbarFill.Clear or TaskbarFill.Blur)
            {
                stack.Children.Add(Labelled(look.Fill == TaskbarFill.Blur ? "TINT STRENGTH" : "OPACITY",
                    SliderRow(0, 100, look.Opacity, "%", v => SetLook(situation, LookFor(situation) with { Opacity = v }))));
            }
            if (look.Fill == TaskbarFill.Blur)
            {
                stack.Children.Add(Labelled("BLUR AMOUNT",
                    SliderRow(0, 100, look.BlurStrength, "%", v => SetLook(situation, LookFor(situation) with { BlurStrength = v }))));
            }
        }

        var line = Capsule(look.ShowLine, v => SetLook(situation, LookFor(situation) with { ShowLine = v }));
        W.Automation.AutomationProperties.SetName(line, $"{situation} top line");
        stack.Children.Add(Labelled("LINE ALONG THE TOP", line));
    }

    private W.UIElement Swatches(TaskbarSituation situation, WC.StackPanel stack)
    {
        var panel = new WC.WrapPanel();
        string current = LookFor(situation).Colour;
        foreach (string hex in Palette)
        {
            var dot = new WC.Button
            {
                Style = (W.Style)FindResource("Dot"),
                Background = Brush(hex),
                ToolTip = hex,
                Tag = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase) ? "selected" : null,
            };
            dot.Click += (_, _) =>
            {
                SetLook(situation, LookFor(situation) with { Colour = hex });
                FillLookBody(stack, situation);
            };
            panel.Children.Add(dot);
        }
        bool custom = !Palette.Contains(current, StringComparer.OrdinalIgnoreCase);
        var pick = Ghost(custom ? $"Custom  {current}" : "Custom…", () =>
        {
            uint rgb = TaskbarLook.ParseRgb(LookFor(situation).Colour);
            using var dialog = new ColorDialog { FullOpen = true, AnyColor = true, Color = Color.FromArgb((int)(0xFF000000 | rgb)) };
            if (dialog.ShowDialog(new NativeOwner(new WindowInteropHelper(this).Handle)) != System.Windows.Forms.DialogResult.OK) return;
            SetLook(situation, LookFor(situation) with { Colour = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}" });
            FillLookBody(stack, situation);
        }, 4);
        panel.Children.Add(pick);
        return panel;
    }

    // ------------------------------------------------------------------ building blocks

    // Colours and corners are resource references, so a theme or corners change applies to the page as it is.

    private static WC.Border TileBorder()
    {
        var tile = new WC.Border
        {
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(18, 16, 18, 16),
            Margin = new W.Thickness(0, 0, 0, 10),
        };
        tile.SetResourceReference(WC.Border.BackgroundProperty, "Tile");
        tile.SetResourceReference(WC.Border.BorderBrushProperty, "TileEdge");
        tile.SetResourceReference(WC.Border.CornerRadiusProperty, "RadiusTile");
        return tile;
    }

    private static WC.TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 15, FontWeight = W.FontWeights.SemiBold, Margin = new W.Thickness(0, 4, 0, 0),
        TextWrapping = W.TextWrapping.Wrap,
    };

    private static WC.Primitives.UniformGrid Columns() => new() { Columns = 2 };

    private W.UIElement SliderTile(string tag, string title, string hint, int min, int max, int value, string unit, Action<int> changed)
    {
        var tile = TileBorder();
        tile.Margin = new W.Thickness(0, 0, 10, 10);
        var stack = new WC.StackPanel();
        stack.Children.Add(Caps(tag));
        stack.Children.Add(Heading(title));
        stack.Children.Add(Muted(hint, 12));
        var slider = SliderRow(min, max, value, unit, changed);
        if (slider is WC.Grid g) W.Automation.AutomationProperties.SetName(g.Children[0], title);
        ((W.FrameworkElement)slider).Margin = new W.Thickness(0, 12, 0, 0);
        stack.Children.Add(slider);
        tile.Child = stack;
        return tile;
    }

    private W.UIElement SwitchTile(string tag, string title, string hint, bool on, Action<bool> changed)
    {
        var tile = TileBorder();
        tile.Margin = new W.Thickness(0, 0, 10, 10);
        var dock = new WC.DockPanel();
        var sw = Capsule(on, changed);
        W.Automation.AutomationProperties.SetName(sw, title);
        WC.DockPanel.SetDock(sw, WC.Dock.Right);
        sw.VerticalAlignment = W.VerticalAlignment.Top;
        dock.Children.Add(sw);
        var stack = new WC.StackPanel { Margin = new W.Thickness(0, 0, 12, 0) };
        stack.Children.Add(Caps(tag));
        stack.Children.Add(Heading(title));
        stack.Children.Add(Muted(hint, 12));
        dock.Children.Add(stack);
        tile.Child = dock;
        return tile;
    }

    private W.UIElement Labelled(string caption, W.UIElement control)
    {
        var grid = new WC.Grid { Margin = new W.Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(150) });
        grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(1, W.GridUnitType.Star) });
        var c = Caps(caption);
        c.VerticalAlignment = W.VerticalAlignment.Center;
        grid.Children.Add(c);
        if (control is W.FrameworkElement fe)
        {
            fe.HorizontalAlignment = W.HorizontalAlignment.Left;
            fe.VerticalAlignment = W.VerticalAlignment.Center;
        }
        WC.Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private W.UIElement SliderRow(int min, int max, int value, string unit, Action<int> changed)
    {
        var grid = new WC.Grid { MinWidth = 280 };
        grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(1, W.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(60) });
        var slider = new WC.Slider
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max),
            IsSnapToTickEnabled = true, TickFrequency = 1, LargeChange = 1, SmallChange = 1,
            Style = (W.Style)FindResource("PillSlider"),
        };
        var label = new WC.TextBlock
        {
            Text = $"{(int)slider.Value} {unit}", FontSize = 13, FontWeight = W.FontWeights.SemiBold,
            VerticalAlignment = W.VerticalAlignment.Center, TextAlignment = W.TextAlignment.Right,
        };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = $"{(int)e.NewValue} {unit}";
            changed((int)e.NewValue);
        };
        grid.Children.Add(slider);
        WC.Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        return grid;
    }

    private WC.CheckBox Capsule(bool on, Action<bool> changed)
    {
        var box = new WC.CheckBox { Style = (W.Style)FindResource("Capsule"), IsChecked = on };
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    private WC.Button Ghost(string text, Action click, double leftMargin = 0)
    {
        var b = new WC.Button { Content = text, Style = (W.Style)FindResource("Ghost"), Margin = new W.Thickness(leftMargin, 0, 0, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    private static WC.TextBlock Caps(string text)
    {
        var t = new WC.TextBlock { Text = text, FontSize = 10.5, FontWeight = W.FontWeights.Bold };
        t.SetResourceReference(WC.TextBlock.ForegroundProperty, "Faint");
        return t;
    }

    private static WC.TextBlock Muted(string text, double size)
    {
        var t = new WC.TextBlock { Text = text, FontSize = size, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0, 2, 0, 0) };
        t.SetResourceReference(WC.TextBlock.ForegroundProperty, "Muted");
        return t;
    }

    private static WC.TextBlock Note(string text)
    {
        var t = Muted(text, 12.5);
        t.Margin = new W.Thickness(2, 2, 0, 14);
        return t;
    }

    private static WM.SolidColorBrush Brush(string hex, byte alpha = 255)
    {
        var c = (WM.Color)WM.ColorConverter.ConvertFromString(hex);
        c.A = alpha;
        return new WM.SolidColorBrush(c);
    }

    // ------------------------------------------------------------------ live preview

    private void LoadWallpaper()
    {
        try
        {
            nint taskbar = TaskbarLocator.FindPrimary();
            var monitor = taskbar != 0 ? Win32.MonitorRect(taskbar) : new RectI(0, 0, 1920, 1080);
            var info = WallpaperInfo.For(monitor);
            _wallpaper = new Bitmap(monitor.Width, monitor.Height);
            using var g = Graphics.FromImage(_wallpaper);
            g.Clear(info.Background);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            info.Draw(g, monitor);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Log.Write("preview wallpaper unavailable: " + ex.Message);
            _wallpaper = null;
        }
    }

    /// <summary>Draws the mock taskbar over the bottom of the wallpaper, using the current settings.</summary>
    private void RenderPreview(bool background)
    {
        double w = Preview.ActualWidth, h = Preview.ActualHeight;
        if (w < 10 || h < 10) return;

        // The bottom-centre of the wallpaper, at a size where the taskbar is clearly visible.
        if (background || _previewImage is null)
        {
            if (_wallpaper is not null)
            {
                int cropW = Math.Min(_wallpaper.Width, 1300);
                int cropH = Math.Min(_wallpaper.Height, (int)(cropW * h / w));
                var crop = new Rectangle((_wallpaper.Width - cropW) / 2, _wallpaper.Height - cropH, cropW, cropH);
                using var part = _wallpaper.Clone(crop, _wallpaper.PixelFormat);
                _previewImage = ToSource(part);
                _previewScale = w / cropW;
            }
            PreviewWallpaper.Source = _previewImage;
        }

        PreviewDock.Children.Clear();
        double s = _previewScale;
        double barH = 48 * s;
        double barTop = h - barH;
        double mt = _settings.MarginTop * s, mb = _settings.MarginBottom * s;
        double pillTop = barTop + mt, pillH = Math.Max(4, barH - mt - mb);
        double radius = Math.Min(_settings.CornerRadius * s, pillH / 2);
        double pad = _settings.PaddingX * s;

        int icons = 9;
        double appsW = icons * 44 * s + pad * 2;
        double appsLeft = (w - appsW) / 2;
        double trayW = 230 * s + pad * 2;
        double edge = Math.Max(_settings.EdgeMargin * s, 2);
        double trayLeft = w - trayW - edge;

        var look = _settings.Appearance.Desktop;
        if (!_settings.SeparateTray)
        {
            DrawPill(appsLeft, pillTop, trayLeft + trayW - appsLeft, pillH, radius, look, 1.0);
        }
        else
        {
            DrawPill(appsLeft, pillTop, appsW, pillH, radius, look, 1.0);
            DrawPill(trayLeft, pillTop, trayW, pillH, radius, look, _settings.HideTrayUntilHover ? 0.35 : 1.0);
        }

        // Mock app icons and tray.
        WM.Color[] tones = { Hex("#A8D8FF"), Hex("#FFD3B6"), Hex("#A6EBD3"), Hex("#F6B7D2"), Hex("#D4C4FB"), Hex("#FFF1A8"), Hex("#B5EAD7"), Hex("#C7CEEA"), Hex("#FFDAC1") };
        double icon = 24 * s, cy = barTop + (barH - icon) / 2;
        for (int i = 0; i < icons; i++)
        {
            double x = appsLeft + pad + i * 44 * s + (44 * s - icon) / 2;
            var tone = tones[i];
            if (_settings.Appearance.MonochromeIcons)
            {
                byte y = (byte)((tone.R * 77 + tone.G * 150 + tone.B * 29) >> 8);
                tone = WM.Color.FromRgb(y, y, y);
            }
            AddShape(new WS.Rectangle { Width = icon, Height = icon, RadiusX = 5 * s, RadiusY = 5 * s, Fill = new WM.SolidColorBrush(tone) }, x, cy);
        }
        double trayOpacity = _settings.HideTrayUntilHover ? 0.35 : 1.0;
        for (int i = 0; i < 4; i++)
        {
            var glyph = new WS.Ellipse { Width = 10 * s, Height = 10 * s, Fill = WM.Brushes.White, Opacity = 0.75 * trayOpacity };
            AddShape(glyph, trayLeft + pad + 14 * s + i * 30 * s, barTop + (barH - 10 * s) / 2);
        }
        var clock = new WC.TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm"), Foreground = WM.Brushes.White, FontSize = Math.Max(9, 13 * s),
            Opacity = trayOpacity,
        };
        WC.Canvas.SetLeft(clock, trayLeft + trayW - pad - 60 * s);
        WC.Canvas.SetTop(clock, barTop + (barH - 18 * s) / 2);
        PreviewDock.Children.Add(clock);
    }

    private void DrawPill(double x, double y, double width, double height, double radius, TaskbarLook look, double opacity)
    {
        var holder = new WC.Grid
        {
            Width = width, Height = height, Opacity = opacity,
            Clip = new WM.RectangleGeometry(new W.Rect(0, 0, width, height), radius, radius),
        };

        switch (look.Fill)
        {
            case TaskbarFill.Blur when _previewImage is not null:
            {
                // The same piece of wallpaper, blurred, then tinted.
                double s = _previewScale;
                var brush = new WM.ImageBrush(_previewImage)
                {
                    ViewboxUnits = WM.BrushMappingMode.Absolute,
                    Viewbox = new W.Rect((x - 20) / s, (y - 20) / s, (width + 40) / s, (height + 40) / s),
                    Stretch = WM.Stretch.Fill,
                };
                var blurred = new WS.Rectangle
                {
                    Width = width + 40, Height = height + 40, Margin = new W.Thickness(-20), Fill = brush,
                    Effect = new WM.Effects.BlurEffect { Radius = 6 + look.BlurStrength * 0.25, KernelType = WM.Effects.KernelType.Gaussian },
                };
                holder.Children.Add(blurred);
                holder.Children.Add(new WS.Rectangle { Fill = Brush(look.Colour, (byte)(look.Opacity * 255 / 100)) });
                break;
            }
            case TaskbarFill.Opaque:
                holder.Children.Add(new WS.Rectangle { Fill = Brush(look.Colour) });
                break;
            case TaskbarFill.Clear:
                holder.Children.Add(new WS.Rectangle { Fill = Brush(look.Colour, (byte)(look.Opacity * 255 / 100)) });
                break;
            default: // Windows' own dark taskbar
                holder.Children.Add(new WS.Rectangle { Fill = Brush("#1F1F1F", 240) });
                break;
        }
        if (look.ShowLine)
            holder.Children.Add(new WS.Rectangle { Height = 1, VerticalAlignment = W.VerticalAlignment.Top, Fill = Brush("#FFFFFF", 30) });

        WC.Canvas.SetLeft(holder, x);
        WC.Canvas.SetTop(holder, y);
        PreviewDock.Children.Add(holder);
    }

    private void AddShape(W.UIElement shape, double x, double y)
    {
        WC.Canvas.SetLeft(shape, x);
        WC.Canvas.SetTop(shape, y);
        PreviewDock.Children.Add(shape);
    }

    private static WM.Color Hex(string hex) => (WM.Color)WM.ColorConverter.ConvertFromString(hex);

    // ------------------------------------------------------------------ helpers

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write("could not open " + target + ": " + ex.Message);
        }
    }

    private static BitmapSource ToSource(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    private BitmapSource IconSource(int size)
    {
        using var bmp = IconArt.Draw(size, _settings.SettingsTheme);
        return ToSource(bmp);
    }

    /// <summary>Lets a WinForms dialog sit on top of this WPF window.</summary>
    private sealed class NativeOwner(nint handle) : System.Windows.Forms.IWin32Window
    {
        public nint Handle { get; } = handle;
    }
}
