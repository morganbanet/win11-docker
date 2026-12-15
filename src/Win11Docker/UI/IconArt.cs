using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Win11Docker.UI;

/// <summary>
/// The Win11 Docker icon, in the colours of each settings theme: a rounded tile with a dock along its
/// bottom (a long pill holding app icons, and a short pill for the tray) under a faint window.
/// Dark is an ink tile with the blue-to-mint dock; Cafe is a cream tile with a caramel dock. Drawn
/// per size so it stays crisp from the 16 px tray icon up to 256 px.
/// </summary>
public static class IconArt
{
    public static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

    private sealed record Palette(
        Color TileTop, Color TileBottom, Color Edge, int Shine,
        Color DockFrom, Color DockTo, Color Window, Color[] Apps);

    private static Palette For(WindowTheme theme) => theme switch
    {
        WindowTheme.Cafe => new(
            TileTop: Hex(0xFBF6EF), TileBottom: Hex(0xEADBC6), Edge: Hex(0xC9AE8C), Shine: 90,
            DockFrom: Hex(0xD2AE88), DockTo: Hex(0xA47A57), Window: Color.FromArgb(150, 0x8A, 0x64, 0x46),
            Apps: [Hex(0xFBF6EF), Hex(0xF3E3CE), Hex(0x5A3E2E)]),
        _ => new(
            TileTop: Hex(0x262A33), TileBottom: Hex(0x121417), Edge: Hex(0x3A404C), Shine: 28,
            DockFrom: Hex(0xA8D8FF), DockTo: Hex(0xA6EBD3), Window: Color.FromArgb(150, 0xA8, 0xD8, 0xFF),
            Apps: [Hex(0x16181D), Hex(0x2B3340), Hex(0x16181D)]),
    };

    public static Bitmap Draw(int size, WindowTheme theme = WindowTheme.Dark)
    {
        var c = For(theme);
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float s = size;
        float inset = size <= 20 ? 0.5f : s * 0.04f;
        var tile = new RectangleF(inset, inset, s - inset * 2, s - inset * 2);
        float radius = s * 0.24f;

        using (var path = Rounded(tile, radius))
        using (var fill = new LinearGradientBrush(tile, c.TileTop, c.TileBottom, 90f))
        {
            g.FillPath(fill, path);
            if (size >= 48)
            {
                // A soft highlight on the upper half for depth. The brush runs a little past the area
                // it fills, so GDI+ doesn't wrap its first colour onto the last row as a hard line.
                var top = new RectangleF(tile.X, tile.Y, tile.Width, tile.Height * 0.55f);
                var span = RectangleF.Inflate(top, 0, 2);
                using var shine = new LinearGradientBrush(span, Color.FromArgb(c.Shine, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f);
                var clip = g.Clip;
                g.SetClip(path);
                g.FillRectangle(shine, top);
                g.Clip = clip;
            }
            // A thin edge, so the tile keeps its shape on a taskbar or window of the same shade.
            using var edge = new Pen(c.Edge, Math.Max(1f, s * 0.02f));
            g.DrawPath(edge, path);
        }

        // The dock: a long pill and a short one, sitting in the lower part of the tile.
        float dockH = Math.Max(3f, s * 0.22f);
        float dockY = tile.Bottom - s * 0.16f - dockH;
        float left = tile.X + s * 0.14f, right = tile.Right - s * 0.14f;
        float gap = Math.Max(1.5f, s * 0.05f);
        float trayW = (right - left) * 0.24f;
        var apps = new RectangleF(left, dockY, right - left - trayW - gap, dockH);
        var tray = new RectangleF(apps.Right + gap, dockY, trayW, dockH);
        var dockSpan = new RectangleF(left - 1, dockY, right - left + 2, dockH);

        using (var dock = new LinearGradientBrush(dockSpan, c.DockFrom, c.DockTo, 0f))
        {
            using (var p = Rounded(apps, dockH / 2)) g.FillPath(dock, p);
            using (var p = Rounded(tray, dockH / 2)) g.FillPath(dock, p);
        }

        // App icons in the long pill, when there is room for them.
        if (size >= 24)
        {
            float dot = dockH * 0.5f;
            float spacing = (apps.Width - dot * c.Apps.Length) / (c.Apps.Length + 1);
            for (int i = 0; i < c.Apps.Length; i++)
            {
                var r = new RectangleF(apps.X + spacing * (i + 1) + dot * i, apps.Y + (dockH - dot) / 2, dot, dot);
                using var b = new SolidBrush(c.Apps[i]);
                using var p = Rounded(r, dot * 0.3f);
                g.FillPath(b, p);
            }
        }

        // A faint window shape above the dock on large sizes, so it reads as a desktop.
        if (size >= 48)
        {
            var window = new RectangleF(tile.X + s * 0.22f, tile.Y + s * 0.2f, s * 0.48f, s * 0.3f);
            using var pen = new Pen(c.Window, Math.Max(1f, s * 0.018f));
            using var p = Rounded(window, s * 0.05f);
            g.DrawPath(pen, p);
        }
        return bmp;
    }

    private static Color Hex(int rgb) => Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    /// <summary>
    /// An .ico file holding every size: 256 px as PNG, smaller ones as 32-bit bitmaps (the form
    /// every icon reader understands).
    /// </summary>
    public static byte[] BuildIco(WindowTheme theme = WindowTheme.Dark)
    {
        var images = Sizes.Select(size =>
        {
            using var bmp = Draw(size, theme);
            return (size, data: size >= 256 ? Png(bmp) : Dib(bmp));
        }).ToList();

        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((short)0);            // reserved
        w.Write((short)1);            // icon
        w.Write((short)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, data) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);         // palette
            w.Write((byte)0);
            w.Write((short)1);        // planes
            w.Write((short)32);       // bits per pixel
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in images) w.Write(data);
        return output.ToArray();
    }

    private static byte[] Png(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>An icon image entry as a DIB: header, BGRA rows bottom-up, then an all-zero AND mask.</summary>
    private static byte[] Dib(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int maskStride = ((w + 31) / 32) * 4;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(40);            // BITMAPINFOHEADER size
        bw.Write(w);
        bw.Write(h * 2);         // colour + mask
        bw.Write((short)1);
        bw.Write((short)32);
        bw.Write(0);             // BI_RGB
        bw.Write(w * h * 4 + maskStride * h);
        bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[w * 4];
            for (int y = h - 1; y >= 0; y--)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                bw.Write(row);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        bw.Write(new byte[maskStride * h]);
        return ms.ToArray();
    }

    /// <summary>The icon for the notification area, at the size Windows wants for this display.</summary>
    public static Icon TrayIcon(WindowTheme theme = WindowTheme.Dark)
    {
        using var ms = new MemoryStream(BuildIco(theme));
        using var all = new Icon(ms);
        return new Icon(all, SystemInformation.SmallIconSize);
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        if (d <= 0.5f)
        {
            p.AddRectangle(r);
            return p;
        }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
