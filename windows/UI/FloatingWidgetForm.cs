using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;

namespace MinabOpenVPN.UI;

public sealed class FloatingWidgetForm : Form
{
    [DllImport("Gdi32.dll", EntryPoint = "CreateRoundRectRgn")]
    private static extern IntPtr CreateRoundRectRgn(
        int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

    [DllImport("Gdi32.dll", EntryPoint = "DeleteObject")]
    private static extern bool DeleteObject(IntPtr hObject);

    private readonly AppController _app;
    private readonly Action _openMain;
    private readonly Action? _onClosedByUser;
    private Point _dragStart;
    private bool _dragging;
    private bool _hoverOrb;
    private bool _hoverClose;

    private readonly Rectangle _orbRect = new(10, 10, 40, 40);
    private readonly Rectangle _closeRect = new(192, 6, 18, 18);

    protected override bool ShowWithoutActivation => true;

    public FloatingWidgetForm(AppController app, Action openMain, Action? onClosedByUser = null)
    {
        _app = app;
        _openMain = openMain;
        _onClosedByUser = onClosedByUser;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Width = 216;
        Height = 60;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual;

        var s = _app.Settings;
        if (s.FloatingWidgetX >= 0 && s.FloatingWidgetY >= 0)
        {
            Location = new Point(s.FloatingWidgetX, s.FloatingWidgetY);
        }
        else
        {
            var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
            Location = new Point(area.Right - Width - 20, area.Bottom - Height - 20);
        }

        EnsureOnScreen();
        UpdateRoundRegion();
    }

    public void EnsureOnScreen()
    {
        var rect = new Rectangle(Left, Top, Width, Height);
        bool visible = Screen.AllScreens.Any(sc =>
        {
            var inter = Rectangle.Intersect(sc.WorkingArea, rect);
            return inter.Width >= 32 && inter.Height >= 24;
        });
        if (!visible)
        {
            var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
            Location = new Point(area.Right - Width - 20, area.Bottom - Height - 20);
        }
    }

    private void UpdateRoundRegion()
    {
        IntPtr hrgn = IntPtr.Zero;
        try
        {
            hrgn = CreateRoundRectRgn(0, 0, Width, Height, 22, 22);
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

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool dark = IsDarkMode();
        var bg = dark ? Color.FromArgb(245, 22, 24, 34) : Color.FromArgb(248, 255, 255, 255);
        var border = dark ? Color.FromArgb(65, 255, 255, 255) : Color.FromArgb(45, 32, 42, 102);
        var textPrimary = dark ? Color.White : Color.FromArgb(21, 26, 53);
        var textSecondary = dark ? Color.FromArgb(154, 163, 199) : Color.FromArgb(100, 108, 146);

        g.Clear(bg);
        using (var bp = new Pen(border, 1.5f))
        using (var borderPath = RoundedRect(new Rectangle(1, 1, Width - 3, Height - 3), 20))
        {
            g.DrawPath(bp, borderPath);
        }

        // State-colored Mini Orb
        var st = _app.Vpn.State;
        var (c1, c2) = st switch
        {
            VpnConnectState.Connected => (Color.FromArgb(52, 211, 153), Color.FromArgb(5, 150, 105)),
            VpnConnectState.Connecting => (Color.FromArgb(251, 191, 36), Color.FromArgb(234, 88, 12)),
            VpnConnectState.Disconnecting => (Color.FromArgb(251, 113, 133), Color.FromArgb(225, 29, 72)),
            _ => (Color.FromArgb(124, 127, 242), Color.FromArgb(75, 75, 200))
        };

        if (_hoverOrb)
        {
            using var halo = new SolidBrush(Color.FromArgb(40, c1));
            var haloRect = Rectangle.Inflate(_orbRect, 3, 3);
            g.FillEllipse(halo, haloRect);
        }

        using (var ob = new LinearGradientBrush(_orbRect, c1, c2, 45f))
            g.FillEllipse(ob, _orbRect);
        using (var rim = new Pen(Color.FromArgb(_hoverOrb ? 210 : 140, Color.White), 1.4f))
            g.DrawEllipse(rim, _orbRect);
        using (var p = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawArc(p, _orbRect.X + 12, _orbRect.Y + 12, 16, 16, -52, 284);
            g.DrawLine(p, _orbRect.X + 20, _orbRect.Y + 9, _orbRect.X + 20, _orbRect.Y + 18);
        }

        var profile = _app.FindProfile(_app.Vpn.ActiveProfileUuid) ??
                      _app.FindProfile(_app.Settings.DefaultVpnUuid) ??
                      _app.LastUsedOrFirst() ??
                      ProfileLogicService.BestProfile(_app.GetProfilesCopy(), _app.Stale);
        string title = !string.IsNullOrEmpty(_app.Vpn.ActiveProfileName)
            ? _app.Vpn.ActiveProfileName
            : (profile?.Name ?? "Minab OpenVPN");

        string sub = st switch
        {
            VpnConnectState.Connected => $"↓ {TrayManager.FormatBps(_app.Vpn.CurrentDownBps)}  ↑ {TrayManager.FormatBps(_app.Vpn.CurrentUpBps)}",
            VpnConnectState.Connecting => "Connecting...",
            VpnConnectState.Disconnecting => "Disconnecting...",
            _ => "Ready · Click orb"
        };

        using var titleFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 8f, FontStyle.Regular);
        using var tBrush = new SolidBrush(textPrimary);
        using var sBrush = new SolidBrush(st == VpnConnectState.Connected ? Color.FromArgb(13, 179, 124) : textSecondary);
        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        g.DrawString(title, titleFont, tBrush, new RectangleF(58, 11, 132, 20), sf);
        g.DrawString(sub, subFont, sBrush, new RectangleF(58, 32, 146, 18), sf);

        // Subtle close button (hides widget)
        if (_hoverClose)
        {
            using var hoverBg = new SolidBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(24, 21, 26, 53));
            g.FillEllipse(hoverBg, _closeRect);
        }
        using var xPen = new Pen(_hoverClose ? textPrimary : textSecondary, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(xPen, _closeRect.Left + 5, _closeRect.Top + 5, _closeRect.Right - 5, _closeRect.Bottom - 5);
        g.DrawLine(xPen, _closeRect.Right - 5, _closeRect.Top + 5, _closeRect.Left + 5, _closeRect.Bottom - 5);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        if (_closeRect.Contains(e.Location))
        {
            _app.Settings.FloatingWidgetEnabled = false;
            _app.SaveAllProfilesAndMeta();
            Hide();
            _onClosedByUser?.Invoke();
            return;
        }
        if (_orbRect.Contains(e.Location))
        {
            if (_app.Tester.IsRunning || _app.Vpn.State == VpnConnectState.Disconnecting)
                return;
            if (_app.Vpn.State is VpnConnectState.Connected or VpnConnectState.Connecting)
            {
                _ = _app.Vpn.DisconnectAsync(true);
            }
            else
            {
                var target = _app.FindProfile(_app.Settings.DefaultVpnUuid)
                             ?? _app.LastUsedOrFirst()
                             ?? ProfileLogicService.BestProfile(_app.GetProfilesCopy(), _app.Stale);
                if (target == null)
                {
                    _openMain();
                    return;
                }
                if (!OpenVpnManager.IsAdministrator())
                    _openMain();
                _ = _app.ConnectOrToggleAsync(target.Uuid);
            }
            return;
        }
        _dragging = true;
        _dragStart = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Location = new Point(Left + e.X - _dragStart.X, Top + e.Y - _dragStart.Y);
            return;
        }
        bool nextOrb = _orbRect.Contains(e.Location);
        bool nextClose = _closeRect.Contains(e.Location);
        Cursor = (nextOrb || nextClose) ? Cursors.Hand : Cursors.Default;
        if (nextOrb != _hoverOrb || nextClose != _hoverClose)
        {
            _hoverOrb = nextOrb;
            _hoverClose = nextClose;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = Cursors.Default;
        if (_hoverOrb || _hoverClose)
        {
            _hoverOrb = false;
            _hoverClose = false;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            _dragging = false;
            EnsureOnScreen();
            _app.Settings.FloatingWidgetX = Left;
            _app.Settings.FloatingWidgetY = Top;
            _app.SaveAllProfilesAndMeta();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (!_orbRect.Contains(e.Location) && !_closeRect.Contains(e.Location))
            _openMain();
    }

    private bool IsDarkMode()
    {
        if (_app.Settings.ThemeMode == 2) return true;
        if (_app.Settings.ThemeMode == 1) return false;
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = k?.GetValue("AppsUseLightTheme");
            return val is int iv && iv == 0;
        }
        catch { return false; }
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
