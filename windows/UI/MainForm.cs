using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;

namespace MinabOpenVPN.UI;

public sealed class MainForm : Form
{
    private const uint WmClose = 0x0010;
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint dwThreadId, EnumWindowsProc lpfn, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool DestroyIcon(IntPtr handle);

    private const int WmSetIcon = 0x0080;
    private static readonly IntPtr IconSmall = IntPtr.Zero;
    private static readonly IntPtr IconBig = new(1);

    private readonly AppController _app;
    private readonly List<string> _pendingExternalFiles = new();
    private Icon? _appIcon;
    private Icon? _smallAppIcon;
    private readonly WebView2 _webView;
    private readonly WebBridge _bridge;
    private readonly TrayManager? _tray;
    private readonly FloatingWidgetForm? _widget;
    private readonly StatusToastForm? _statusToast;
    private readonly bool _smokeTest;
    private readonly string? _autoConnectUuid;
    private readonly bool _autoRealTest;
    private bool _allowExit;
    private bool _webViewSuspended;

    public MainForm(
        AppController app,
        bool smokeTest,
        bool startMinimized,
        string? autoConnectUuid,
        bool autoRealTest,
        IReadOnlyList<string>? initialFiles = null)
    {
        _app = app;
        _smokeTest = smokeTest;
        _autoConnectUuid = autoConnectUuid;
        _autoRealTest = autoRealTest;
        if (initialFiles != null && initialFiles.Count > 0)
            _pendingExternalFiles.AddRange(initialFiles);

        Text = AppConstants.AppName;
        MinimumSize = new Size(390, 640);
        Size = new Size(
            Math.Clamp(_app.Settings.WindowWidth, 390, 1400),
            Math.Clamp(_app.Settings.WindowHeight, 640, 1400));

        var (bigIcon, smallIcon) = LoadAppIcons();
        _appIcon = bigIcon;
        _smallAppIcon = smallIcon;
        if (_appIcon != null)
            Icon = _appIcon;

        if (smokeTest)
        {
            ShowInTaskbar = false;
            Opacity = 0;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-2000, -2000);
            WindowState = FormWindowState.Normal;
        }
        else if (_app.Settings.WindowX >= 0 && _app.Settings.WindowY >= 0)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(_app.Settings.WindowX, _app.Settings.WindowY);
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
        }

        if (!smokeTest && startMinimized)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = !_app.Settings.MinimizeToTray;
        }

        if (!smokeTest)
        {
            _widget = new FloatingWidgetForm(_app, ShowAndFocus, () =>
            {
                _tray?.Refresh();
                _app.RaiseProfilesChanged();
            });
            _tray = new TrayManager(_app, ShowAndFocus, SetWidgetVisible, ExitCleanly);
            _statusToast = new StatusToastForm(ShowAndFocus);
            _app.StateSnapshotChanged += OnSnapshotChanged;
            _app.ConnectionAlertRequested += OnConnectionAlertRequested;
            if (_app.Settings.FloatingWidgetEnabled)
                _widget.Show();
        }

        _bridge = new WebBridge(_app, this, SetWidgetVisible, RefreshChrome);

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            AllowExternalDrop = true,
            DefaultBackgroundColor = Color.FromArgb(245, 245, 250)
        };
        Controls.Add(_webView);

        Load += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        System.Windows.Forms.Timer? smokeDialogTimer = null;
        try
        {
            var userDataDir = Path.Combine(_app.Storage.DataDir, "webview2");
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await _webView.EnsureCoreWebView2Async(env);
            _webView.AllowExternalDrop = true;

            var webUiDir = Path.Combine(AppContext.BaseDirectory, "WebUI");
            if (!Directory.Exists(webUiDir))
                webUiDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "WebUI"));

            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "minab.local", webUiDir, CoreWebView2HostResourceAccessKind.Allow);

            _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _webView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;

            _bridge.Attach(_webView.CoreWebView2);

            if (_smokeTest)
            {
                var closedHandles = new HashSet<IntPtr>();
                smokeDialogTimer = new System.Windows.Forms.Timer { Interval = 100 };
                smokeDialogTimer.Tick += (_, _) =>
                {
                    EnumThreadWindows(GetCurrentThreadId(), (hWnd, _) =>
                    {
                        if (!IsWindowVisible(hWnd) || closedHandles.Contains(hWnd)) return true;
                        var sb = new StringBuilder(64);
                        if (GetClassName(hWnd, sb, sb.Capacity) > 0 && sb.ToString() == "#32770")
                        {
                            closedHandles.Add(hWnd);
                            _bridge.MarkNativeDialogVerified();
                            PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                        }
                        return true;
                    }, IntPtr.Zero);
                };
                smokeDialogTimer.Start();
            }

            var initTask = _app.InitializeAsync(!_smokeTest);
            _webView.Source = new Uri(_smokeTest ? "https://minab.local/index.html?smoke=1" : "https://minab.local/index.html");

            if (_smokeTest)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var completed = await Task.WhenAny(_bridge.SmokeTestTask, Task.Delay(25000, cts.Token));
                smokeDialogTimer?.Stop();
                smokeDialogTimer?.Dispose();
                smokeDialogTimer = null;

                bool jsOk = completed == _bridge.SmokeTestTask && _bridge.SmokeTestTask.Result.Ok;
                bool ok = jsOk && _bridge.NativeDialogVerified;
                var detail = completed == _bridge.SmokeTestTask ? _bridge.SmokeTestTask.Result.Detail : "timeout";
                Console.WriteLine(ok
                    ? $"SMOKE_TEST_OK ({detail})"
                    : $"SMOKE_TEST_FAIL: jsOk={jsOk} dialogVerified={_bridge.NativeDialogVerified} detail={detail}");
                Environment.ExitCode = ok ? 0 : 1;
                _allowExit = true;
                Application.Exit();
                return;
            }

            await initTask;
            if (!string.IsNullOrEmpty(_autoConnectUuid))
                await _app.ConnectOrToggleAsync(_autoConnectUuid);
            else if (_autoRealTest && OpenVpnManager.IsAdministrator())
                _ = Task.Run(() => _app.Tester.RunRealTestAsync(_app.Profiles, _app.GetProfilesCopy()));
        }
        catch (Exception ex)
        {
            smokeDialogTimer?.Stop();
            smokeDialogTimer?.Dispose();
            _app.Diag.RecordCrash(ex, "MainForm.InitAsync");
            if (_smokeTest)
            {
                Console.WriteLine("SMOKE_TEST_FAIL: " + ex.Message);
                Environment.ExitCode = 1;
                _allowExit = true;
                Application.Exit();
            }
            else
            {
                MessageBox.Show(
                    $"Failed to initialize WebView2 UI:\n{ex.Message}\n\nPlease ensure Microsoft Edge WebView2 Runtime is installed.",
                    AppConstants.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void RefreshChrome()
    {
        _tray?.Refresh();
        if (_widget != null && !_widget.IsDisposed && _widget.Visible)
            _widget.Invalidate();
    }

    private void OnConnectionAlertRequested(bool connected, string serverName)
    {
        if (IsDisposed || _smokeTest) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                if (_app.Settings.ShowConnectionPopup && _statusToast != null && !_statusToast.IsDisposed)
                {
                    var lang = ResolveAppLangCode();
                    var title = ResolveAlertTitle(connected, lang);
                    bool rtl = lang is "fa" or "ar";
                    _statusToast.ShowAlert(connected, title, serverName, IsDarkMode(), rtl);
                }
                if (_app.Settings.PlayConnectionSound)
                {
                    ConnectionSoundPlayer.Play(connected);
                }
            });
        }
        catch { }
    }

    private string ResolveAppLangCode()
    {
        var setting = _app.Settings.Language;
        if (string.IsNullOrWhiteSpace(setting) || setting.Equals("system", StringComparison.OrdinalIgnoreCase))
        {
            var iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            return iso is "fa" or "ar" or "tr" or "ru" or "de" or "fr" or "zh" ? iso : "en";
        }
        return setting.Trim().ToLowerInvariant();
    }

    private static string ResolveAlertTitle(bool connected, string lang)
    {
        var key = connected ? "minab_conn_alert_connected" : "minab_conn_alert_disconnected";
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "WebUI", "assets", "i18n", $"{lang}.json");
            if (!File.Exists(path))
                path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "WebUI", "assets", "i18n", $"{lang}.json"));
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    var v = el.GetString();
                    if (!string.IsNullOrWhiteSpace(v)) return v;
                }
            }
        }
        catch { }
        if (lang == "fa")
            return connected ? "وی‌پی‌ان متصل شد" : "وی‌پی‌ان قطع شد";
        return connected ? "VPN Connected" : "VPN Disconnected";
    }

    private bool IsDarkMode()
    {
        if (_app.Settings.ThemeMode == 2) return true;
        if (_app.Settings.ThemeMode == 1) return false;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = k?.GetValue("AppsUseLightTheme");
            return val is int iv && iv == 0;
        }
        catch { return false; }
    }

    private void OnSnapshotChanged()
    {
        if (IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                _tray?.Refresh();
                if (_widget != null && _widget.Visible)
                    _widget.Invalidate();
            });
        }
        catch { }
    }

    private void SetWidgetVisible(bool visible)
    {
        if (_widget == null || _widget.IsDisposed) return;
        if (visible)
        {
            _widget.EnsureOnScreen();
            if (!_widget.Visible) _widget.Show();
            _widget.Invalidate();
        }
        else if (_widget.Visible)
        {
            _widget.Hide();
        }
    }

    private async Task SuspendWebViewAsync()
    {
        if (_webViewSuspended || _webView?.CoreWebView2 == null) return;
        _webViewSuspended = true;
        try { await _webView.CoreWebView2.TrySuspendAsync(); }
        catch { _webViewSuspended = false; }
    }

    public IReadOnlyList<string> TakePendingExternalFiles()
    {
        lock (_pendingExternalFiles)
        {
            if (_pendingExternalFiles.Count == 0) return Array.Empty<string>();
            var copy = _pendingExternalFiles.ToList();
            _pendingExternalFiles.Clear();
            return copy;
        }
    }

    public void QueueExternalFiles(IReadOnlyList<string> paths)
    {
        if (IsDisposed || paths.Count == 0) return;
        lock (_pendingExternalFiles)
            _pendingExternalFiles.AddRange(paths);
        ShowAndFocus();
        var copy = paths.ToList();
        _bridge.PostMessage(new { eventName = "externalFilesOpened", payload = new { paths = copy } });
    }

    public void ShowAndFocus()
    {
        if (IsDisposed) return;
        if (!ShowInTaskbar) ShowInTaskbar = true;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        if (_webViewSuspended && _webView?.CoreWebView2 != null)
        {
            try { _webView.CoreWebView2.Resume(); } catch { }
            _webViewSuspended = false;
            _bridge.PostMessage(new { eventName = "profilesChanged", payload = (object?)null });
        }
        Activate();
    }

    public void RequestExit()
    {
        _allowExit = true;
        Close();
    }

    private void ExitCleanly() => RequestExit();

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_smokeTest && !_allowExit && _app.Settings.MinimizeToTray &&
            e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _ = SuspendWebViewAsync();
            return;
        }

        if (!_smokeTest && WindowState == FormWindowState.Normal)
        {
            _app.Settings.WindowWidth = Width;
            _app.Settings.WindowHeight = Height;
            _app.Settings.WindowX = Left;
            _app.Settings.WindowY = Top;
            _app.SaveAllProfilesAndMeta();
        }

        _app.Diag.Breadcrumb("APP closed cleanly");
        _app.StateSnapshotChanged -= OnSnapshotChanged;
        _app.ConnectionAlertRequested -= OnConnectionAlertRequested;
        _tray?.Dispose();
        _widget?.Close();
        _statusToast?.Close();
        base.OnFormClosing(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowIcons();
    }

    private void ApplyWindowIcons()
    {
        try
        {
            if (_smallAppIcon != null)
                SendMessage(Handle, WmSetIcon, IconSmall, _smallAppIcon.Handle);
            if (_appIcon != null)
                SendMessage(Handle, WmSetIcon, IconBig, _appIcon.Handle);
        }
        catch { }
    }

    private static (Icon? Big, Icon? Small) LoadAppIcons()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "minab.ico");
            if (File.Exists(icoPath))
            {
                var big = new Icon(icoPath, 48, 48);
                var small = new Icon(icoPath, 16, 16);
                return (big, small);
            }
        }
        catch { }

        try
        {
            var pngPath = Path.Combine(AppContext.BaseDirectory, "WebUI", "assets", "logo.png");
            if (File.Exists(pngPath))
            {
                using var fs = File.OpenRead(pngPath);
                using var raw = new Bitmap(fs);
                return (BitmapToIcon(raw, 48), BitmapToIcon(raw, 16));
            }
        }
        catch { }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted != null)
                {
                    var big = new Icon(extracted, 48, 48);
                    var small = new Icon(extracted, 16, 16);
                    extracted.Dispose();
                    return (big, small);
                }
            }
        }
        catch { }

        return (null, null);
    }

    private static Icon BitmapToIcon(Bitmap src, int size)
    {
        using var scaled = new Bitmap(size, size);
        using (var g = Graphics.FromImage(scaled))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(src, new Rectangle(0, 0, size, size));
        }
        var hIcon = scaled.GetHicon();
        var icon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);
        return icon;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _appIcon?.Dispose();
            _smallAppIcon?.Dispose();
            _tray?.Dispose();
            _widget?.Dispose();
            _statusToast?.Dispose();
            _webView?.Dispose();
        }
        base.Dispose(disposing);
    }
}
