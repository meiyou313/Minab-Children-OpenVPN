using System.Drawing;
using System.Drawing.Drawing2D;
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

    private void UpdateIcon(VpnConnectState state)
    {
        var (c1, c2) = state switch
        {
            VpnConnectState.Connected => (Color.FromArgb(52, 211, 153), Color.FromArgb(5, 150, 105)),
            VpnConnectState.Connecting => (Color.FromArgb(251, 191, 36), Color.FromArgb(234, 88, 12)),
            VpnConnectState.Disconnecting => (Color.FromArgb(251, 113, 133), Color.FromArgb(225, 29, 72)),
            _ => (Color.FromArgb(124, 127, 242), Color.FromArgb(75, 75, 200))
        };

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new LinearGradientBrush(new Rectangle(2, 2, 28, 28), c1, c2, 45f);
            g.FillEllipse(brush, 2, 2, 28, 28);
            using var rim = new Pen(Color.FromArgb(140, Color.White), 1.6f);
            g.DrawEllipse(rim, 3, 3, 26, 26);

            // Power glyph
            using var p = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(p, 10, 10, 12, 12, -52, 284);
            g.DrawLine(p, 16, 8, 16, 15);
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
    }
}
