using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Win11Docker.Native;

namespace Win11Docker.Taskbar;

/// <summary>
/// Makes the "Blur" look: a blurred, tinted picture of the part of the desktop wallpaper that is
/// behind the taskbar. The Explorer component shows it as the taskbar's background, which looks
/// like frosted glass. (Windows' own blur cannot be used on the taskbar from outside Explorer, and
/// inside Explorer it does not reach the desktop.) Maximised windows stop above the taskbar, so
/// what is behind it is almost always the wallpaper.
/// </summary>
internal sealed class WallpaperBlur
{
    private const int CheckEveryMs = 2000;

    private string? _key;      // what the current picture was made from
    private string? _path;     // the current picture
    private long _nextCheck;

    /// <summary>
    /// The picture for the taskbar <paramref name="taskbar"/> with the given tint, made or reused.
    /// Null if the wallpaper cannot be read (the caller then shows the tint colour alone).
    /// </summary>
    public string? PictureFor(nint taskbar, uint tintArgb, int strength, long now)
    {
        if (_path is not null && now < _nextCheck && _key is not null && _key.EndsWith($"|{tintArgb:X8}|{strength}", StringComparison.Ordinal))
            return _path;
        _nextCheck = now + CheckEveryMs;

        try
        {
            if (Win32.WindowRect(taskbar) is not { } window) return null;
            var monitor = Win32.MonitorRect(taskbar);
            if (monitor.IsEmpty) return null;

            var wallpaper = WallpaperInfo.For(monitor);
            // The strip the taskbar covers when it is in place (the same whether it is shown or
            // slid away by auto-hide, since the picture moves with the window).
            bool top = AutoHideController.IsDockedTop(window, monitor);
            var strip = new RectI(window.Left - monitor.Left, top ? 0 : monitor.Height - window.Height,
                                  window.Right - monitor.Left, top ? window.Height : monitor.Height);

            string key = $"{wallpaper.Key}|{monitor}|{strip}|{tintArgb:X8}|{strength}";
            if (key == _key && _path is not null && File.Exists(_path)) return _path;

            string path = Render(wallpaper, monitor, strip, tintArgb, strength, key);
            _key = key;
            _path = path;
            Log.Write($"blur picture made for {strip.Width}x{strip.Height} from {(wallpaper.File ?? "a plain colour")}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException
                                       or ArgumentException or ExternalException or InvalidOperationException)
        {
            Log.Write("blur picture failed: " + ex.Message);
            _key = null;
            return _path; // keep showing the last good one, if any
        }
    }

    private static string Render(WallpaperInfo wallpaper, RectI monitor, RectI strip, uint tintArgb, int strength, string key)
    {
        // 1. The wallpaper as Windows draws it on this monitor, but only the part we need (with a
        //    margin, so the blur near the edges has something to blur).
        int margin = 32;
        var area = new RectI(strip.Left - margin, strip.Top - margin, strip.Right + margin, strip.Bottom + margin);
        using var desk = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(desk))
        {
            g.Clear(wallpaper.Background);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(-area.Left, -area.Top);
            wallpaper.Draw(g, monitor);
        }

        // 2. Blur: shrink, blur cheaply, grow back (smooth and fast).
        int factor = 4;
        int sw = Math.Max(1, area.Width / factor), sh = Math.Max(1, area.Height / factor);
        using var small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(desk, new Rectangle(0, 0, sw, sh));
        }
        int radius = Math.Clamp(2 + strength / 10, 2, 12); // strength 0..100
        BoxBlur(small, radius, passes: 3);

        using var blurred = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(blurred))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(small, new Rectangle(-factor / 2, -factor / 2, area.Width + factor, area.Height + factor));
        }

        // 3. Cut out the strip, tint it, and write it in the component's format.
        int w = strip.Width, h = strip.Height;
        var pixels = new byte[w * h * 4];
        var data = blurred.LockBits(new Rectangle(margin, margin, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * w * 4, w * 4);
        }
        finally
        {
            blurred.UnlockBits(data);
        }

        int ta = (int)(tintArgb >> 24), tr = (int)(tintArgb >> 16) & 255, tg = (int)(tintArgb >> 8) & 255, tb = (int)tintArgb & 255;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)((pixels[i] * (255 - ta) + tb * ta) / 255);
            pixels[i + 1] = (byte)((pixels[i + 1] * (255 - ta) + tg * ta) / 255);
            pixels[i + 2] = (byte)((pixels[i + 2] * (255 - ta) + tr * ta) / 255);
            pixels[i + 3] = 255;
        }

        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Win11Docker", "blur");
        Directory.CreateDirectory(dir);
        // A new name per picture: the component may still be reading the previous one.
        string name = $"taskbar-{(uint)key.GetHashCode():x8}.bgra";
        string path = Path.Combine(dir, name);
        using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write))
        using (var writer = new BinaryWriter(file))
        {
            writer.Write(w);
            writer.Write(h);
            writer.Write(pixels);
        }
        File.Move(path + ".tmp", path, overwrite: true);

        // Tidy up older pictures.
        foreach (var old in Directory.GetFiles(dir, "taskbar-*.bgra"))
        {
            if (!old.Equals(path, StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddMinutes(-1))
            {
                try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        return path;
    }

    /// <summary>In-place box blur, run several times (approximates a Gaussian).</summary>
    private static void BoxBlur(Bitmap bitmap, int radius, int passes)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int w = bitmap.Width, h = bitmap.Height, stride = data.Stride;
        var a = new byte[stride * h];
        var b = new byte[stride * h];
        Marshal.Copy(data.Scan0, a, 0, a.Length);
        for (int p = 0; p < passes; p++)
        {
            BlurLine(a, b, w, h, stride, radius, horizontal: true);
            BlurLine(b, a, w, h, stride, radius, horizontal: false);
        }
        Marshal.Copy(a, 0, data.Scan0, a.Length);
        bitmap.UnlockBits(data);
    }

    private static void BlurLine(byte[] src, byte[] dst, int w, int h, int stride, int r, bool horizontal)
    {
        int lines = horizontal ? h : w, length = horizontal ? w : h;
        int window = r * 2 + 1;
        for (int line = 0; line < lines; line++)
        {
            for (int c = 0; c < 4; c++)
            {
                int Index(int i) => horizontal
                    ? line * stride + Math.Clamp(i, 0, length - 1) * 4 + c
                    : Math.Clamp(i, 0, length - 1) * stride + line * 4 + c;
                int sum = 0;
                for (int i = -r; i <= r; i++) sum += src[Index(i)];
                for (int i = 0; i < length; i++)
                {
                    dst[Index(i)] = (byte)(sum / window);
                    sum += src[Index(i + r + 1)] - src[Index(i - r)];
                }
            }
        }
    }
}

/// <summary>The current desktop wallpaper of one monitor and how Windows lays it out.</summary>
internal sealed class WallpaperInfo
{
    private const int Center = 0, Tile = 1, Stretch = 2, Fit = 3, Fill = 4, Span = 5;

    public string? File { get; private init; }
    public int Position { get; private init; }
    public Color Background { get; private init; }
    public RectI Virtual { get; private init; } // all monitors, for Span
    public string Key { get; private init; } = "";

    public static WallpaperInfo For(RectI monitor)
    {
        var dw = (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"))!)!;
        try
        {
            string? id = null;
            uint count = dw.GetMonitorDevicePathCount();
            var all = RectI.Union(default, default);
            for (uint i = 0; i < count; i++)
            {
                string path = dw.GetMonitorDevicePathAt(i);
                var r = dw.GetMonitorRECT(path).ToRectI();
                all = RectI.Union(all, r);
                if (r == monitor) id = path;
            }

            string? file = null;
            try
            {
                file = dw.GetWallpaper(id);
            }
            catch (COMException)
            {
                file = null; // different wallpapers per monitor and no match: use the plain colour
            }
            if (string.IsNullOrWhiteSpace(file) || !System.IO.File.Exists(file)) file = null;

            uint colour = dw.GetBackgroundColor(); // COLORREF 0x00BBGGRR
            int position = dw.GetPosition();
            string stamp = file is null ? "" : System.IO.File.GetLastWriteTimeUtc(file).Ticks.ToString();
            return new WallpaperInfo
            {
                File = file,
                Position = position,
                Background = Color.FromArgb((int)(colour & 255), (int)(colour >> 8) & 255, (int)(colour >> 16) & 255),
                Virtual = all,
                Key = $"{file}|{stamp}|{position}|{colour:X6}",
            };
        }
        finally
        {
            Marshal.ReleaseComObject(dw);
        }
    }

    /// <summary>Draws the wallpaper as it appears on <paramref name="monitor"/>, in monitor coordinates.</summary>
    public void Draw(Graphics g, RectI monitor)
    {
        if (File is null) return;
        using var image = Image.FromFile(File);
        int mw = monitor.Width, mh = monitor.Height, iw = image.Width, ih = image.Height;
        switch (Position)
        {
            case Stretch:
                g.DrawImage(image, new Rectangle(0, 0, mw, mh));
                break;
            case Fit:
            {
                double s = Math.Min((double)mw / iw, (double)mh / ih);
                int w = (int)Math.Round(iw * s), h = (int)Math.Round(ih * s);
                g.DrawImage(image, new Rectangle((mw - w) / 2, (mh - h) / 2, w, h));
                break;
            }
            case Center:
                g.DrawImage(image, new Rectangle((mw - iw) / 2, (mh - ih) / 2, iw, ih));
                break;
            case Tile:
                using (var brush = new TextureBrush(image))
                    g.FillRectangle(brush, 0, 0, mw, mh);
                break;
            case Span when !Virtual.IsEmpty:
            {
                // One picture across all monitors, filling their bounding box.
                double s = Math.Max((double)Virtual.Width / iw, (double)Virtual.Height / ih);
                int w = (int)Math.Round(iw * s), h = (int)Math.Round(ih * s);
                int x = Virtual.Left + (Virtual.Width - w) / 2 - monitor.Left;
                int y = Virtual.Top + (Virtual.Height - h) / 2 - monitor.Top;
                g.DrawImage(image, new Rectangle(x, y, w, h));
                break;
            }
            default: // Fill
            {
                double s = Math.Max((double)mw / iw, (double)mh / ih);
                int w = (int)Math.Round(iw * s), h = (int)Math.Round(ih * s);
                g.DrawImage(image, new Rectangle((mw - w) / 2, (mh - h) / 2, w, h));
                break;
            }
        }
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        Win32.RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
        void SetBackgroundColor(uint colour);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
    }
}
