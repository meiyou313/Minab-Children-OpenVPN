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
    private readonly ToolStripMenuItem _connectMenu;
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
        _connectMenu = new ToolStripMenuItem("Connect");
        _connectMenu.DropDownOpening += (_, _) => PopulateConnectSubmenu();
        menu.Opening += (_, _) => PopulateConnectSubmenu();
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
        menu.Items.Add(_connectMenu);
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
        _connectMenu.Enabled = !_app.Tester.IsRunning && _app.Profiles.Count > 0;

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
                using var raw = new Bitmap(fs);
                _logoBitmap = CropTransparentPadding(raw);
                return _logoBitmap;
            }
            var ico = Path.Combine(AppContext.BaseDirectory, "Assets", "minab.ico");
            if (File.Exists(ico))
            {
                using var icon = new Icon(ico, 48, 48);
                using var raw = icon.ToBitmap();
                _logoBitmap = CropTransparentPadding(raw);
                return _logoBitmap;
            }
        }
        catch { }
        return null;
    }

    private static Bitmap CropTransparentPadding(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (src.GetPixel(x, y).A > 16)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (maxX < minX || maxY < minY)
            return new Bitmap(src);

        int cw = maxX - minX + 1;
        int ch = maxY - minY + 1;
        int side = Math.Max(cw, ch);
        var squared = new Bitmap(side, side);
        using (var g = Graphics.FromImage(squared))
        {
            g.Clear(Color.Transparent);
            g.DrawImage(src, new Rectangle((side - cw) / 2, (side - ch) / 2, cw, ch), new Rectangle(minX, minY, cw, ch), GraphicsUnit.Pixel);
        }
        return squared;
    }

    private void PopulateConnectSubmenu()
    {
        _connectMenu.DropDownItems.Clear();
        var profiles = _app.GetProfilesCopy();
        if (profiles.Count == 0 || _app.Tester.IsRunning)
        {
            _connectMenu.DropDownItems.Add(new ToolStripMenuItem("No servers available") { Enabled = false });
            return;
        }

        var bestItem = new ToolStripMenuItem("Connect to best server", null, (_, _) =>
        {
            _ = _app.ConnectBestAsync();
            if (!OpenVpnManager.IsAdministrator()) _showMain();
        });
        bestItem.Font = new Font(bestItem.Font, FontStyle.Bold);
        _connectMenu.DropDownItems.Add(bestItem);

        var lastUsed = profiles.Where(p => p.LastUsed > 0).OrderByDescending(p => p.LastUsed).FirstOrDefault();
        if (lastUsed != null)
        {
            var label = lastUsed.Name.Length > 34 ? lastUsed.Name[..34] + "..." : lastUsed.Name;
            var recentItem = new ToolStripMenuItem($"Last: {label}", null, (_, _) => ConnectFromTray(lastUsed.Uuid))
            {
                Checked = string.Equals(lastUsed.Uuid, _app.Vpn.ActiveProfileUuid, StringComparison.OrdinalIgnoreCase) &&
                          _app.Vpn.State != VpnConnectState.Disconnected
            };
            _connectMenu.DropDownItems.Add(recentItem);
        }

        _connectMenu.DropDownItems.Add(new ToolStripSeparator());

        // Favorites submenu
        var favMenu = new ToolStripMenuItem("Favorites");
        var favSet = new HashSet<string>(_app.Favorites, StringComparer.OrdinalIgnoreCase);
        var favProfiles = ProfileLogicService.BestServers(
            profiles.Where(p => favSet.Contains(p.Uuid)),
            _app.Stale);
        if (favProfiles.Count == 0)
        {
            favMenu.DropDownItems.Add(new ToolStripMenuItem("(No favorites yet)") { Enabled = false });
        }
        else
        {
            foreach (var p in favProfiles.Take(15))
                favMenu.DropDownItems.Add(BuildServerMenuItem(p));
        }
        _connectMenu.DropDownItems.Add(favMenu);

        // Fastest working submenu
        var fastMenu = new ToolStripMenuItem("Fastest working");
        var fastest = ProfileLogicService.BestServers(profiles, _app.Stale, healthyOnly: true).Take(8).ToList();
        if (fastest.Count == 0)
        {
            fastMenu.DropDownItems.Add(new ToolStripMenuItem("(Run Ping or Real Test)") { Enabled = false });
        }
        else
        {
            foreach (var p in fastest)
                fastMenu.DropDownItems.Add(BuildServerMenuItem(p));
        }
        _connectMenu.DropDownItems.Add(fastMenu);

        // By group submenu
        var groupsMenu = new ToolStripMenuItem("By group");
        var orderedGroups = ProfileLogicService.GetAllCategories(_app.Categories, profiles);
        int groupAdded = 0;
        foreach (var gName in orderedGroups)
        {
            var members = ProfileLogicService.BestServers(
                profiles.Where(p => p.Groups.Any(g => string.Equals(g, gName, StringComparison.OrdinalIgnoreCase))),
                _app.Stale);
            if (members.Count == 0) continue;
            groupAdded++;
            var sub = new ToolStripMenuItem($"{gName} ({members.Count})");
            foreach (var p in members.Take(12))
                sub.DropDownItems.Add(BuildServerMenuItem(p));
            groupsMenu.DropDownItems.Add(sub);
            if (groupAdded >= 16) break;
        }
        if (groupAdded == 0)
        {
            groupsMenu.DropDownItems.Add(new ToolStripMenuItem("(No groups)") { Enabled = false });
        }
        _connectMenu.DropDownItems.Add(groupsMenu);
    }

    private ToolStripMenuItem BuildServerMenuItem(VpnProfile p)
    {
        var score = p.LastRealMs > 0
            ? $" · Real {p.LastRealMs} ms"
            : (p.LastPingMs > 0 ? $" · {p.LastPingMs} ms" : "");
        var name = p.Name.Length > 32 ? p.Name[..32] + "..." : p.Name;
        var item = new ToolStripMenuItem($"{name}{score}", null, (_, _) => ConnectFromTray(p.Uuid))
        {
            Checked = string.Equals(p.Uuid, _app.Vpn.ActiveProfileUuid, StringComparison.OrdinalIgnoreCase) &&
                      _app.Vpn.State != VpnConnectState.Disconnected
        };
        return item;
    }

    private void ConnectFromTray(string uuid)
    {
        _ = _app.ConnectOrToggleAsync(uuid);
        if (!OpenVpnManager.IsAdministrator()) _showMain();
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
