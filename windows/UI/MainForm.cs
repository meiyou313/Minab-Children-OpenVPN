using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;

namespace MinabOpenVPN.UI;

public sealed class MainForm : Form
{
    private readonly AppController _app;
    private readonly WebView2 _webView;
    private readonly WebBridge _bridge;
    private readonly TrayManager? _tray;
    private readonly FloatingWidgetForm? _widget;
    private readonly bool _smokeTest;
    private readonly string? _autoConnectUuid;
    private readonly bool _autoRealTest;
    private bool _allowExit;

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

        if (_app.Settings.WindowX >= 0 && _app.Settings.WindowY >= 0 && !smokeTest)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(_app.Settings.WindowX, _app.Settings.WindowY);
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
        }

        if (smokeTest)
        {
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
        }
        else if (startMinimized)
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
            DefaultBackgroundColor = Color.FromArgb(245, 245, 250)
        };
        Controls.Add(_webView);

        Load += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            var userDataDir = Path.Combine(_app.Storage.DataDir, "webview2");
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await _webView.EnsureCoreWebView2Async(env);

            var webUiDir = Path.Combine(AppContext.BaseDirectory, "WebUI");
            if (!Directory.Exists(webUiDir))
                webUiDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "WebUI"));

            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "minab.local", webUiDir, CoreWebView2HostResourceAccessKind.Allow);

            _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _webView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;

            _bridge.Attach(_webView.CoreWebView2);

            var initTask = _app.InitializeAsync();
            _webView.Source = new Uri("https://minab.local/index.html");

            if (_smokeTest)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                var completed = await Task.WhenAny(_bridge.SmokeTestTask, Task.Delay(18000, cts.Token));
                bool ok = completed == _bridge.SmokeTestTask && _bridge.SmokeTestTask.Result;
                Console.WriteLine(ok ? "SMOKE_TEST_OK" : "SMOKE_TEST_FAIL");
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

    public void ShowAndFocus()
    {
        if (IsDisposed) return;
        if (!ShowInTaskbar) ShowInTaskbar = true;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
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
