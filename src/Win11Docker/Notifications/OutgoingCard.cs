using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Win11Docker.Native;
using Win11Docker.Taskbar;

namespace Win11Docker.Notifications;

/// <summary>A picture of a leaving notification card, sliding out past the left screen edge.</summary>
internal sealed class OutgoingCard : IDisposable
{
    private readonly PictureForm _form;
    private readonly int _x, _y, _width, _height, _edge;
    private nint _memoryDc, _bitmap, _previous;

    public OutgoingCard(RectI card, Bitmap photo, int edge, int radius)
    {
        _x = card.Left;
        _y = card.Top;
        _width = card.Width;
        _height = card.Height;
        _edge = edge;

        // Only what lies inside the card's rounded outline.
        using var shaped = new Bitmap(_width, _height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(shaped))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new TextureBrush(photo);
            if (radius > 0)
            {
                using var path = new GraphicsPath();
                int d = radius * 2;
                path.AddArc(0, 0, d, d, 180, 90);
                path.AddArc(_width - d - 1, 0, d, d, 270, 90);
                path.AddArc(_width - d - 1, _height - d - 1, d, d, 0, 90);
                path.AddArc(0, _height - d - 1, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(brush, path);
            }
            else
            {
                g.FillRectangle(brush, 0, 0, _width, _height);
            }
        }

        _bitmap = shaped.GetHbitmap(Color.FromArgb(0));
        _memoryDc = Win32.CreateCompatibleDC(0);
        _previous = Win32.SelectObject(_memoryDc, _bitmap);

        _form = new PictureForm(new Rectangle(_x, _y, _width, _height));
        _ = _form.Handle;
        SetProgress(0);
        _form.Show();
    }

    /// <summary>0 = where the card rested, 1 = entirely past the left edge.</summary>
    public void SetProgress(double progress)
    {
        int travel = _x + _width - _edge;
        int left = _x - (int)Math.Round(Math.Clamp(progress, 0, 1) * travel);
        // Whatever has passed the edge is cut off rather than drawn beyond it (another monitor may be there).
        int skip = Math.Max(0, _edge - left);
        int visible = _width - skip;
        if (visible <= 0)
        {
            Win32.ShowWindow(_form.Handle, Win32.SW_HIDE);
            return;
        }
        var destination = new Win32.POINT { X = left + skip, Y = _y };
        var size = new Win32.SIZE { Cx = visible, Cy = _height };
        var source = new Win32.POINT { X = skip, Y = 0 };
        var blend = new Win32.BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 /* per-pixel alpha */ };
        Win32.UpdateLayeredWindow(_form.Handle, 0, ref destination, ref size, _memoryDc, ref source, 0,
                                  ref blend, Win32.ULW_ALPHA);
    }

    public void Dispose()
    {
        _form.Dispose();
        if (_memoryDc != 0)
        {
            Win32.SelectObject(_memoryDc, _previous);
            Win32.DeleteDC(_memoryDc);
            _memoryDc = 0;
        }
        if (_bitmap != 0)
        {
            Win32.DeleteObject(_bitmap);
            _bitmap = 0;
        }
    }

    private sealed class PictureForm : Form
    {
        public PictureForm(Rectangle bounds)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(1, 1);
            Bounds = bounds;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST
                              | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
                return cp;
            }
        }
    }
}
