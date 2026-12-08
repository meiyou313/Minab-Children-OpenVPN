using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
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

    private readonly AppController _app;
    private readonly WebView2 _webView;
    private readonly WebBridge _bridge;
    private readonly TrayManager? _tray;
    private readonly FloatingWidgetForm? _widget;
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
        bool autoRealTest)
    {
        _app = app;
        _smokeTest = smokeTest;
        _autoConnectUuid = autoConnectUuid;
        _autoRealTest = autoRealTest;

        Text = AppConstants.AppName;
        MinimumSize = new Size(390, 640);
        Size = new Size(
            Math.Clamp(_app.Settings.WindowWidth, 390, 1400),
            Math.Clamp(_app.Settings.WindowHeight, 640, 1400));

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "minab.ico");
        if (File.Exists(icoPath))
        {
            try { Icon = new Icon(icoPath); } catch { }
        }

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
            _widget = new FloatingWidgetForm(_app, ShowAndFocus);
            _tray = new TrayManager(_app, ShowAndFocus, SetWidgetVisible, ExitCleanly);
            _app.StateSnapshotChanged += OnSnapshotChanged;
            if (_app.Settings.FloatingWidgetEnabled)
                _widget.Show();
        }

        _bridge = new WebBridge(_app, this, SetWidgetVisible, () => _tray?.Refresh());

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

            var initTask = _app.InitializeAsync();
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
        _tray?.Dispose();
        _widget?.Close();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray?.Dispose();
            _widget?.Dispose();
            _webView?.Dispose();
        }
        base.Dispose(disposing);
    }
}
