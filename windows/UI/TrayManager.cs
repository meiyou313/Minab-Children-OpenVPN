using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;

namespace MinabOpenVPN.UI;

public sealed class TrayManager : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool DestroyIcon(IntPtr handle);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private readonly AppController _app;
    private readonly Action _showMain;
    private readonly Action<bool> _toggleWidget;
    private readonly Action _exitApp;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _widgetItem;
    private readonly ToolStripMenuItem _connectMenu;
    private readonly ToolStripMenuItem _disconnectItem;
    private readonly Font _menuFont;
    private readonly Font _menuBoldFont;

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

        _menuFont = CreateModernFont(FontStyle.Regular, 9.5f);
        _menuBoldFont = CreateModernFont(FontStyle.Bold, 9.5f);

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = true,
            ShowCheckMargin = false,
            Font = _menuFont,
            Padding = new Padding(5, 6, 5, 6)
        };
        ConfigureDropDownStyling(_menu);

        var openItem = new ToolStripMenuItem("Open Minab OpenVPN", null, (_, _) => _showMain())
        {
            Font = _menuBoldFont,
            Tag = "icon:open",
            Padding = new Padding(4, 6, 10, 6)
        };
        _connectMenu = new ToolStripMenuItem("Connect")
        {
            Tag = "icon:connect",
            Padding = new Padding(4, 6, 10, 6)
        };
        ConfigureDropDownStyling(_connectMenu.DropDown);
        _connectMenu.DropDownOpening += (_, _) => PopulateConnectSubmenu();
        _menu.Opening += (_, _) =>
        {
            ApplyMenuTheme();
            PopulateConnectSubmenu();
        };

        _disconnectItem = new ToolStripMenuItem("Disconnect", null, (_, _) => _ = _app.Vpn.DisconnectAsync(true))
        {
            Tag = "icon:disconnect",
            Padding = new Padding(4, 6, 10, 6)
        };
        _widgetItem = new ToolStripMenuItem("Floating Desktop Widget", null, (_, _) =>
        {
            _app.Settings.FloatingWidgetEnabled = !_app.Settings.FloatingWidgetEnabled;
            _app.SaveAllProfilesAndMeta();
            _toggleWidget(_app.Settings.FloatingWidgetEnabled);
            _app.RaiseProfilesChanged();
            Refresh();
        })
        {
            Tag = "icon:widget",
            Padding = new Padding(4, 6, 10, 6)
        };
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => _exitApp())
        {
            Tag = "icon:exit",
            Padding = new Padding(4, 6, 10, 6)
        };

        _menu.Items.Add(openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_connectMenu);
        _menu.Items.Add(_disconnectItem);
        _menu.Items.Add(_widgetItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        ApplyMenuTheme();

        _notifyIcon = new NotifyIcon
        {
            Text = "Minab OpenVPN",
            Visible = true,
            ContextMenuStrip = _menu
        };
        _notifyIcon.DoubleClick += (_, _) => _showMain();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _showMain();
        };

        Refresh();
    }

    private void ApplyMenuTheme()
    {
        bool dark = IsDarkTheme();
        var renderer = new ModernTrayRenderer(dark);
        ApplyRendererRecursive(_menu, renderer, dark);
    }

    private void ApplyRendererRecursive(ToolStripDropDown dd, ModernTrayRenderer renderer, bool dark)
    {
        dd.Renderer = renderer;
        dd.BackColor = renderer.Palette.Background;
        dd.ForeColor = renderer.Palette.TextPrimary;
        dd.Font = _menuFont;
        foreach (ToolStripItem item in dd.Items)
        {
            if (item is ToolStripMenuItem mi && mi.HasDropDownItems)
            {
                ConfigureDropDownStyling(mi.DropDown);
                ApplyRendererRecursive(mi.DropDown, renderer, dark);
            }
        }
    }

    private void ConfigureDropDownStyling(ToolStripDropDown dd)
    {
        if (dd is ToolStripDropDownMenu ddm)
        {
            ddm.ShowImageMargin = true;
            ddm.ShowCheckMargin = false;
        }
        dd.Padding = new Padding(5, 6, 5, 6);
        dd.DropShadowEnabled = true;
        dd.HandleCreated += (s, _) =>
        {
            if (s is Control c) ApplyRoundedCorners(c.Handle);
        };
        dd.Opening += (s, _) =>
        {
            if (s is ToolStripDropDown drop && drop.IsHandleCreated)
                ApplyRoundedCorners(drop.Handle);
        };
    }

    private static void ApplyRoundedCorners(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int pref = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch { }
    }

    private bool IsDarkTheme()
    {
        if (_app.Settings.ThemeMode == 2) return true;
        if (_app.Settings.ThemeMode == 1) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0;
        }
        catch { }
        return false;
    }

    private static Font CreateModernFont(FontStyle style, float size)
    {
        foreach (var name in new[] { "Segoe UI Variable Text", "Segoe UI", "Tahoma" })
        {
            try
            {
                using var probe = new FontFamily(name);
                if (probe.IsStyleAvailable(style))
                    return new Font(name, size, style, GraphicsUnit.Point);
            }
            catch { }
        }
        return new Font(SystemFonts.MenuFont?.FontFamily ?? FontFamily.GenericSansSerif, size, style);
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
        ConfigureDropDownStyling(_connectMenu.DropDown);

        var profiles = _app.GetProfilesCopy();
        if (profiles.Count == 0 || _app.Tester.IsRunning)
        {
            _connectMenu.DropDownItems.Add(MakeStyledItem("No servers available", enabled: false));
            ApplyMenuTheme();
            return;
        }

        var bestItem = MakeStyledItem("Connect to best server", tag: "icon:bolt", bold: true, onClick: () =>
        {
            _ = _app.ConnectBestAsync();
            if (!OpenVpnManager.IsAdministrator()) _showMain();
        });
        _connectMenu.DropDownItems.Add(bestItem);

        var lastUsed = profiles.Where(p => p.LastUsed > 0).OrderByDescending(p => p.LastUsed).FirstOrDefault();
        if (lastUsed != null)
        {
            var label = lastUsed.Name.Length > 34 ? lastUsed.Name[..34] + "..." : lastUsed.Name;
            var isCur = string.Equals(lastUsed.Uuid, _app.Vpn.ActiveProfileUuid, StringComparison.OrdinalIgnoreCase) &&
                        _app.Vpn.State != VpnConnectState.Disconnected;
            var recentItem = MakeStyledItem($"Last: {label}", tag: "icon:clock", isChecked: isCur, onClick: () => ConnectFromTray(lastUsed.Uuid));
            _connectMenu.DropDownItems.Add(recentItem);
        }

        _connectMenu.DropDownItems.Add(new ToolStripSeparator());

        // Favorites submenu
        var favMenu = MakeStyledItem("Favorites", tag: "icon:star");
        ConfigureDropDownStyling(favMenu.DropDown);
        var favSet = new HashSet<string>(_app.Favorites, StringComparer.OrdinalIgnoreCase);
        var favProfiles = ProfileLogicService.BestServers(
            profiles.Where(p => favSet.Contains(p.Uuid)),
            _app.Stale);
        if (favProfiles.Count == 0)
        {
            favMenu.DropDownItems.Add(MakeStyledItem("(No favorites yet)", enabled: false));
        }
        else
        {
            foreach (var p in favProfiles.Take(15))
                favMenu.DropDownItems.Add(BuildServerMenuItem(p));
        }
        _connectMenu.DropDownItems.Add(favMenu);

        // Fastest working submenu
        var fastMenu = MakeStyledItem("Fastest working", tag: "icon:speed");
        ConfigureDropDownStyling(fastMenu.DropDown);
        var fastest = ProfileLogicService.BestServers(profiles, _app.Stale, healthyOnly: true).Take(8).ToList();
        if (fastest.Count == 0)
        {
            fastMenu.DropDownItems.Add(MakeStyledItem("(Run Ping or Real Test)", enabled: false));
        }
        else
        {
            foreach (var p in fastest)
                fastMenu.DropDownItems.Add(BuildServerMenuItem(p));
        }
        _connectMenu.DropDownItems.Add(fastMenu);

        // By group submenu
        var groupsMenu = MakeStyledItem("By group", tag: "icon:group");
        ConfigureDropDownStyling(groupsMenu.DropDown);
        var orderedGroups = ProfileLogicService.GetAllCategories(_app.Categories, profiles);
        int groupAdded = 0;
        foreach (var gName in orderedGroups)
        {
            var members = ProfileLogicService.BestServers(
                profiles.Where(p => p.Groups.Any(g => string.Equals(g, gName, StringComparison.OrdinalIgnoreCase))),
                _app.Stale);
            if (members.Count == 0) continue;
            groupAdded++;
            var sub = MakeStyledItem($"{gName} ({members.Count})", tag: "icon:group");
            ConfigureDropDownStyling(sub.DropDown);
            foreach (var p in members.Take(12))
                sub.DropDownItems.Add(BuildServerMenuItem(p));
            groupsMenu.DropDownItems.Add(sub);
            if (groupAdded >= 16) break;
        }
        if (groupAdded == 0)
        {
            groupsMenu.DropDownItems.Add(MakeStyledItem("(No groups)", enabled: false));
        }
        _connectMenu.DropDownItems.Add(groupsMenu);

        ApplyMenuTheme();
    }

    private ToolStripMenuItem MakeStyledItem(
        string text,
        string? tag = null,
        bool bold = false,
        bool isChecked = false,
        bool enabled = true,
        Action? onClick = null)
    {
        var item = new ToolStripMenuItem(text)
        {
            Font = bold ? _menuBoldFont : _menuFont,
            Tag = tag,
            Checked = isChecked,
            Enabled = enabled,
            Padding = new Padding(4, 5, 10, 5)
        };
        if (onClick != null)
            item.Click += (_, _) => onClick();
        return item;
    }

    private ToolStripMenuItem BuildServerMenuItem(VpnProfile p)
    {
        var score = p.LastRealMs > 0
            ? $" · Real {p.LastRealMs} ms"
            : (p.LastPingMs > 0 ? $" · {p.LastPingMs} ms" : "");
        var name = p.Name.Length > 32 ? p.Name[..32] + "..." : p.Name;
        var isCur = string.Equals(p.Uuid, _app.Vpn.ActiveProfileUuid, StringComparison.OrdinalIgnoreCase) &&
                    _app.Vpn.State != VpnConnectState.Disconnected;
        string dotTag = p.LastRealMs > 0
            ? "dot:ok"
            : (p.LastPingMs > 0 ? "dot:ping" : "dot:idle");
        return MakeStyledItem($"{name}{score}", tag: dotTag, isChecked: isCur, onClick: () => ConnectFromTray(p.Uuid));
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
        _menu.Dispose();
        _menuFont.Dispose();
        _menuBoldFont.Dispose();
        _currentDynamicIcon?.Dispose();
        _logoBitmap?.Dispose();
    }

    private sealed class TrayPalette
    {
        public Color Background;
        public Color Border;
        public Color HoverFill;
        public Color Separator;
        public Color TextPrimary;
        public Color TextMuted;
        public Color Accent;
        public Color Green;
        public Color Amber;
        public Color Blue;
        public Color Danger;
    }

    private sealed class ModernTrayColorTable : ProfessionalColorTable
    {
        private readonly TrayPalette _p;
        public ModernTrayColorTable(TrayPalette p) { _p = p; UseSystemColors = false; }
        public override Color ToolStripDropDownBackground => _p.Background;
        public override Color MenuBorder => _p.Border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => _p.HoverFill;
        public override Color ImageMarginGradientBegin => _p.Background;
        public override Color ImageMarginGradientMiddle => _p.Background;
        public override Color ImageMarginGradientEnd => _p.Background;
        public override Color SeparatorDark => _p.Separator;
        public override Color SeparatorLight => _p.Separator;
    }

    private sealed class ModernTrayRenderer : ToolStripProfessionalRenderer
    {
        public TrayPalette Palette { get; }

        public ModernTrayRenderer(bool dark) : this(CreatePalette(dark)) { }

        private ModernTrayRenderer(TrayPalette p) : base(new ModernTrayColorTable(p))
        {
            Palette = p;
            RoundedEdges = false;
        }

        private static TrayPalette CreatePalette(bool dark) => dark
            ? new TrayPalette
            {
                Background = Color.FromArgb(26, 29, 44),
                Border = Color.FromArgb(49, 54, 82),
                HoverFill = Color.FromArgb(52, 92, 95, 232),
                Separator = Color.FromArgb(46, 51, 76),
                TextPrimary = Color.FromArgb(241, 243, 252),
                TextMuted = Color.FromArgb(132, 140, 175),
                Accent = Color.FromArgb(134, 139, 255),
                Green = Color.FromArgb(52, 211, 153),
                Amber = Color.FromArgb(251, 191, 36),
                Blue = Color.FromArgb(96, 165, 250),
                Danger = Color.FromArgb(251, 113, 133)
            }
            : new TrayPalette
            {
                Background = Color.FromArgb(252, 252, 255),
                Border = Color.FromArgb(222, 226, 240),
                HoverFill = Color.FromArgb(26, 92, 95, 232),
                Separator = Color.FromArgb(232, 235, 244),
                TextPrimary = Color.FromArgb(21, 26, 53),
                TextMuted = Color.FromArgb(148, 155, 184),
                Accent = Color.FromArgb(88, 92, 230),
                Green = Color.FromArgb(16, 185, 129),
                Amber = Color.FromArgb(245, 158, 11),
                Blue = Color.FromArgb(59, 130, 246),
                Danger = Color.FromArgb(225, 29, 72)
            };

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Palette.Background);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // Keep background seamless instead of painting legacy gray vertical sidebar
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Palette.Border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(Palette.Separator, 1f);
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            if ((e.Item.Selected || e.Item.Pressed) && e.Item.Enabled)
            {
                using var path = RoundedRect(rect, 7);
                using var brush = new SolidBrush(Palette.HoverFill);
                g.FillPath(brush, path);
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Palette.TextMuted : Palette.TextPrimary;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == false ? Palette.TextMuted : Palette.TextPrimary;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            DrawCheckOrTag(e.Graphics, e.ImageRectangle, e.Item as ToolStripMenuItem, isChecked: true);
        }

        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            DrawCheckOrTag(e.Graphics, e.ImageRectangle, e.Item as ToolStripMenuItem, isChecked: (e.Item as ToolStripMenuItem)?.Checked == true);
        }

        private void DrawCheckOrTag(Graphics g, Rectangle rect, ToolStripMenuItem? item, bool isChecked)
        {
            if (item == null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int cx = rect.X + rect.Width / 2;
            int cy = rect.Y + rect.Height / 2;

            if (isChecked)
            {
                using var bg = new SolidBrush(Palette.Accent);
                g.FillEllipse(bg, cx - 7, cy - 7, 14, 14);
                using var pen = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(pen, new[] { new PointF(cx - 3.5f, cy + 0.3f), new PointF(cx - 1f, cy + 3f), new PointF(cx + 3.8f, cy - 2.6f) });
                return;
            }

            var tag = item.Tag as string;
            if (string.IsNullOrEmpty(tag)) return;

            var color = item.Enabled ? Palette.Accent : Palette.TextMuted;
            if (tag == "icon:disconnect" && item.Enabled) color = Palette.Danger;
            if (tag == "icon:star" && item.Enabled) color = Palette.Amber;
            if (tag == "icon:speed" && item.Enabled) color = Palette.Green;
            if (tag == "icon:exit" && item.Enabled) color = Palette.TextMuted;

            if (tag == "dot:ok") { using var b = new SolidBrush(Palette.Green); g.FillEllipse(b, cx - 4, cy - 4, 8, 8); return; }
            if (tag == "dot:ping") { using var b = new SolidBrush(Palette.Amber); g.FillEllipse(b, cx - 4, cy - 4, 8, 8); return; }
            if (tag == "dot:idle") { using var b = new SolidBrush(Palette.TextMuted); g.FillEllipse(b, cx - 3.5f, cy - 3.5f, 7, 7); return; }

            using var p = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            switch (tag)
            {
                case "icon:open":
                    g.DrawRoundedRectangle(p, cx - 6, cy - 5, 12, 10, 2);
                    g.DrawLine(p, cx - 6, cy - 1.5f, cx + 6, cy - 1.5f);
                    break;
                case "icon:connect":
                case "icon:bolt":
                    g.DrawLines(p, new[] { new PointF(cx + 1, cy - 6), new PointF(cx - 4, cy + 0.5f), new PointF(cx + 0.5f, cy + 0.5f), new PointF(cx - 1, cy + 6), new PointF(cx + 4, cy - 0.5f), new PointF(cx - 0.5f, cy - 0.5f) });
                    break;
                case "icon:disconnect":
                    g.DrawArc(p, cx - 5.5f, cy - 5.5f, 11, 11, -55, 290);
                    g.DrawLine(p, cx, cy - 6.5f, cx, cy - 1);
                    break;
                case "icon:widget":
                    g.DrawRoundedRectangle(p, cx - 6, cy - 4.5f, 12, 9, 2);
                    using (var wb = new SolidBrush(color))
                        g.FillEllipse(wb, cx - 3.5f, cy - 2, 4, 4);
                    break;
                case "icon:exit":
                    g.DrawLine(p, cx - 4, cy - 4, cx + 4, cy + 4);
                    g.DrawLine(p, cx + 4, cy - 4, cx - 4, cy + 4);
                    break;
                case "icon:clock":
                case "icon:speed":
                    g.DrawEllipse(p, cx - 5.5f, cy - 5.5f, 11, 11);
                    g.DrawLine(p, cx, cy, cx, cy - 3.2f);
                    g.DrawLine(p, cx, cy, cx + 2.8f, cy + 1.5f);
                    break;
                case "icon:star":
                    using (var sb = new SolidBrush(color))
                        g.FillEllipse(sb, cx - 4, cy - 4, 8, 8);
                    break;
                case "icon:group":
                    g.DrawRoundedRectangle(p, cx - 6, cy - 4.5f, 12, 9, 2);
                    g.DrawLine(p, cx - 6, cy - 2, cx, cy - 2);
                    break;
            }
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}

internal static class GraphicsExt
{
    public static void DrawRoundedRectangle(this Graphics g, Pen p, float x, float y, float w, float h, float r)
    {
        float d = r * 2;
        using var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        g.DrawPath(p, path);
    }
}
