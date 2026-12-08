using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;

namespace MinabOpenVPN.UI;

public sealed class TrayManager : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool DestroyIcon(IntPtr handle);

    private readonly AppController _app;
    private readonly Action _showMain;
    private readonly Action<bool> _toggleWidget;
    private readonly Action _exitApp;
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _widgetItem;
    private readonly ToolStripMenuItem _connectBestItem;
    private readonly ToolStripMenuItem _disconnectItem;

    private VpnConnectState _lastIconState = (VpnConnectState)(-1);
    private Icon? _currentDynamicIcon;
    private Bitmap? _logoBitmap;

    public TrayManager(
        AppController app,
        Action showMain,
        Action<bool> toggleWidget,
        Action exitApp)
    {
        _app = app;
        _showMain = showMain;
        _toggleWidget = toggleWidget;
        _exitApp = exitApp;

        var menu = new ContextMenuStrip();
        _connectBestItem = new ToolStripMenuItem("Connect to best server", null, (_, _) => _ = _app.ConnectBestAsync());
        _disconnectItem = new ToolStripMenuItem("Disconnect", null, (_, _) => _ = _app.Vpn.DisconnectAsync(true));
        _widgetItem = new ToolStripMenuItem("Floating Desktop Widget", null, (_, _) =>
        {
            _app.Settings.FloatingWidgetEnabled = !_app.Settings.FloatingWidgetEnabled;
            _app.SaveAllProfilesAndMeta();
            _toggleWidget(_app.Settings.FloatingWidgetEnabled);
            Refresh();
        });
        var openItem = new ToolStripMenuItem("Open Minab OpenVPN", null, (_, _) => _showMain());
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => _exitApp());

        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_connectBestItem);
        menu.Items.Add(_disconnectItem);
        menu.Items.Add(_widgetItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Text = "Minab OpenVPN",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => _showMain();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _showMain();
        };

        Refresh();
    }

    public void Refresh()
    {
        var state = _app.Vpn.State;
        if (state != _lastIconState)
        {
            _lastIconState = state;
            UpdateIcon(state);
        }

        _widgetItem.Checked = _app.Settings.FloatingWidgetEnabled;
        _disconnectItem.Enabled = state != VpnConnectState.Disconnected;
        _connectBestItem.Enabled = !_app.Tester.IsRunning && _app.Profiles.Count > 0;

        var tip = state switch
        {
            VpnConnectState.Connected when _app.Settings.ShowSpeedNotification =>
                $"Minab · {_app.Vpn.ActiveProfileName}\n↓ {FormatBps(_app.Vpn.CurrentDownBps)}  ↑ {FormatBps(_app.Vpn.CurrentUpBps)}",
            VpnConnectState.Connected => $"Minab · Connected ({_app.Vpn.ActiveProfileName})",
            VpnConnectState.Connecting => $"Minab · Connecting ({_app.Vpn.ActiveProfileName})...",
            VpnConnectState.Disconnecting => "Minab · Disconnecting...",
            _ => "Minab OpenVPN · Disconnected"
        };
        if (tip.Length >= 63) tip = tip[..62];
        _notifyIcon.Text = tip;
    }

    private Bitmap? GetLogoBitmap()
    {
        if (_logoBitmap != null) return _logoBitmap;
        try
        {
            var png = Path.Combine(AppContext.BaseDirectory, "WebUI", "assets", "logo.png");
            if (File.Exists(png))
            {
                using var fs = File.OpenRead(png);
                _logoBitmap = new Bitmap(fs);
                return _logoBitmap;
            }
            var ico = Path.Combine(AppContext.BaseDirectory, "Assets", "minab.ico");
            if (File.Exists(ico))
            {
                using var icon = new Icon(ico, 32, 32);
                _logoBitmap = icon.ToBitmap();
                return _logoBitmap;
            }
        }
        catch { }
        return null;
    }

    private void UpdateIcon(VpnConnectState state)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            var logo = GetLogoBitmap();
            if (logo != null)
            {
                g.DrawImage(logo, new Rectangle(0, 0, 32, 32));
            }
            else
            {
                using var brush = new LinearGradientBrush(new Rectangle(2, 2, 28, 28), Color.FromArgb(124, 127, 242), Color.FromArgb(75, 75, 200), 45f);
                g.FillEllipse(brush, 2, 2, 28, 28);
            }

            if (state != VpnConnectState.Disconnected)
            {
                var dotColor = state switch
                {
                    VpnConnectState.Connected => Color.FromArgb(16, 185, 129),
                    VpnConnectState.Connecting => Color.FromArgb(245, 158, 11),
                    _ => Color.FromArgb(225, 29, 72)
                };
                using var border = new SolidBrush(Color.White);
                g.FillEllipse(border, 19, 19, 12, 12);
                using var dot = new SolidBrush(dotColor);
                g.FillEllipse(dot, 21, 21, 8, 8);
            }
        }

        var hIcon = bmp.GetHicon();
        var nextIcon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);
        _notifyIcon.Icon = nextIcon;
        _currentDynamicIcon?.Dispose();
        _currentDynamicIcon = nextIcon;
    }

    public static string FormatBps(long bps)
    {
        double bytes = bps / 8.0;
        if (bytes < 1024) return $"{bytes:0} B/s";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB/s";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB/s";
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _currentDynamicIcon?.Dispose();
        _logoBitmap?.Dispose();
    }
}
