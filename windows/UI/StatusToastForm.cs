using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MinabOpenVPN.UI;

public sealed class StatusToastForm : Form
{
    [DllImport("Gdi32.dll", EntryPoint = "CreateRoundRectRgn")]
    private static extern IntPtr CreateRoundRectRgn(
        int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

    [DllImport("Gdi32.dll", EntryPoint = "DeleteObject")]
    private static extern bool DeleteObject(IntPtr hObject);

    private readonly Action _onOpenMain;
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly Rectangle _closeRect;

    private bool _connected;
    private bool _dark;
    private bool _rtl;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;

    private bool _fadingIn;
    private bool _fadingOut;
    private bool _hovering;
    private bool _hoverClose;
    private long _shownAtMs;
    private const int HoldDurationMs = 3600;

    protected override bool ShowWithoutActivation => true;

    public StatusToastForm(Action onOpenMain)
    {
        _onOpenMain = onOpenMain;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Width = 304;
        Height = 74;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual;
        Opacity = 0.0;

        _closeRect = new Rectangle(Width - 26, 8, 18, 18);

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _animTimer.Tick += OnAnimTick;

        UpdateRoundRegion();
        AnchorBottomRight();
    }

    public void ShowAlert(bool connected, string title, string subtitle, bool dark, bool rtl)
    {
        _connected = connected;
        _title = title;
        _subtitle = subtitle;
        _dark = dark;
        _rtl = rtl;
        _fadingOut = false;
        _fadingIn = true;
        _shownAtMs = Environment.TickCount64;

        AnchorBottomRight();
        UpdateRoundRegion();
        Invalidate();

        if (!Visible)
        {
            Opacity = 0.0;
            Show();
        }
        _animTimer.Start();
    }

    private void AnchorBottomRight()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 14, area.Bottom - Height - 14);
    }

    private void UpdateRoundRegion()
    {
        IntPtr hrgn = IntPtr.Zero;
        try
        {
            hrgn = CreateRoundRectRgn(0, 0, Width, Height, 18, 18);
            if (hrgn != IntPtr.Zero)
            {
                var prev = Region;
                Region = Region.FromHrgn(hrgn);
                prev?.Dispose();
            }
        }
        catch { }
        finally
        {
            if (hrgn != IntPtr.Zero)
            {
                try { DeleteObject(hrgn); } catch { }
            }
        }
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (_fadingIn)
        {
            double next = Math.Min(1.0, Opacity + 0.14);
            Opacity = next;
            if (next >= 0.99)
            {
                Opacity = 1.0;
                _fadingIn = false;
                _shownAtMs = Environment.TickCount64;
            }
            return;
        }

        if (_fadingOut)
        {
            double next = Math.Max(0.0, Opacity - 0.10);
            Opacity = next;
            if (next <= 0.01)
            {
                _fadingOut = false;
                _animTimer.Stop();
                Hide();
            }
            return;
        }

        if (!_hovering && Environment.TickCount64 - _shownAtMs >= HoldDurationMs)
        {
            _fadingOut = true;
        }
        else
        {
            Invalidate(new Rectangle(12, Height - 4, Width - 24, 3));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var bg = _dark ? Color.FromArgb(248, 22, 25, 38) : Color.FromArgb(250, 255, 255, 255);
        var border = _dark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(42, 32, 42, 102);
        var textPrimary = _dark ? Color.FromArgb(244, 246, 255) : Color.FromArgb(21, 26, 53);
        var textSecondary = _dark ? Color.FromArgb(160, 169, 204) : Color.FromArgb(95, 104, 142);

        g.Clear(bg);
        using (var bp = new Pen(border, 1.3f))
        using (var path = RoundedRect(new Rectangle(1, 1, Width - 3, Height - 3), 16))
        {
            g.DrawPath(bp, path);
        }

        var (c1, c2) = _connected
            ? (Color.FromArgb(52, 211, 153), Color.FromArgb(5, 150, 105))
            : (Color.FromArgb(251, 113, 133), Color.FromArgb(225, 29, 72));

        var badgeRect = new Rectangle(14, 17, 38, 38);
        using (var halo = new SolidBrush(Color.FromArgb(34, c1)))
            g.FillEllipse(halo, Rectangle.Inflate(badgeRect, 3, 3));
        using (var bb = new LinearGradientBrush(badgeRect, c1, c2, 45f))
            g.FillEllipse(bb, badgeRect);

        using (var iconPen = new Pen(Color.White, 2.2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        })
        {
            if (_connected)
            {
                g.DrawLines(iconPen, new[]
                {
                    new PointF(badgeRect.X + 11f, badgeRect.Y + 19.5f),
                    new PointF(badgeRect.X + 16.5f, badgeRect.Y + 25f),
                    new PointF(badgeRect.X + 27f, badgeRect.Y + 13.5f)
                });
            }
            else
            {
                g.DrawArc(iconPen, badgeRect.X + 11, badgeRect.Y + 11, 16, 16, -52, 284);
                g.DrawLine(iconPen, badgeRect.X + 19, badgeRect.Y + 8, badgeRect.X + 19, badgeRect.Y + 17);
            }
        }

        using var titleFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 8.2f, FontStyle.Regular);
        using var tBrush = new SolidBrush(textPrimary);
        using var sBrush = new SolidBrush(textSecondary);
        var sfFlags = StringFormatFlags.NoWrap | (_rtl ? StringFormatFlags.DirectionRightToLeft : 0);
        using var sf = new StringFormat
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = sfFlags,
            Alignment = _rtl ? StringAlignment.Far : StringAlignment.Near
        };

        var titleRect = new RectangleF(62, 15, Width - 94, 21);
        var subRect = new RectangleF(62, 37, Width - 82, 18);
        g.DrawString(_title, titleFont, tBrush, titleRect, sf);
        g.DrawString(string.IsNullOrWhiteSpace(_subtitle) ? "Minab OpenVPN" : _subtitle, subFont, sBrush, subRect, sf);

        // Close X button
        if (_hoverClose)
        {
            using var hoverBg = new SolidBrush(_dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(24, 21, 26, 53));
            g.FillEllipse(hoverBg, _closeRect);
        }
        using var xPen = new Pen(_hoverClose ? textPrimary : textSecondary, 1.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawLine(xPen, _closeRect.Left + 5, _closeRect.Top + 5, _closeRect.Right - 5, _closeRect.Bottom - 5);
        g.DrawLine(xPen, _closeRect.Right - 5, _closeRect.Top + 5, _closeRect.Left + 5, _closeRect.Bottom - 5);

        // Subtle progress accent bar at bottom
        double frac = _fadingIn
            ? 1.0
            : Math.Clamp(1.0 - (Environment.TickCount64 - _shownAtMs) / (double)HoldDurationMs, 0.0, 1.0);
        int barTotalW = Width - 28;
        int barW = Math.Max(0, (int)Math.Round(barTotalW * frac));
        if (barW > 0)
        {
            using var barBrush = new SolidBrush(Color.FromArgb(180, c1));
            g.FillRectangle(barBrush, 14, Height - 4, barW, 2);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovering = true;
        _fadingOut = false;
        Opacity = 1.0;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovering = false;
        _hoverClose = false;
        _shownAtMs = Environment.TickCount64;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool hc = _closeRect.Contains(e.Location);
        Cursor = Cursors.Hand;
        if (hc != _hoverClose)
        {
            _hoverClose = hc;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _animTimer.Stop();
        Hide();
        if (!_closeRect.Contains(e.Location))
        {
            _onOpenMain();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Stop();
            _animTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
