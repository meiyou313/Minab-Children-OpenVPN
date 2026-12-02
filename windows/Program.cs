using System.Windows.Forms;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;
using MinabOpenVPN.UI;

namespace MinabOpenVPN;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool smokeTest = args.Any(a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool realTest = args.Any(a => a.Equals("--realtest", StringComparison.OrdinalIgnoreCase));
        string? connectUuid = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--connect", StringComparison.OrdinalIgnoreCase))
            {
                connectUuid = args[i + 1];
                break;
            }
        }

        Mutex? singleInstance = null;
        if (!smokeTest)
        {
            bool createdNew = false;
            singleInstance = new Mutex(true, @"Local\MinabOpenVPN_SingleInstance", out createdNew);
            if (!createdNew)
            {
                // Brief wait in case elevated relaunch is replacing previous process
                try
                {
                    if (!singleInstance.WaitOne(2000, false))
                    {
                        MessageBox.Show(
                            "Minab OpenVPN is already running (check the System Tray).",
                            AppConstants.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return 0;
                    }
                }
                catch (AbandonedMutexException)
                {
                }
            }
        }

        ApplicationConfiguration.Initialize();

        StorageService? smokeStorage = null;
        if (smokeTest)
        {
            var tmpData = Path.Combine(Path.GetTempPath(), "minab-smoke-" + Guid.NewGuid().ToString("N"));
            smokeStorage = new StorageService(tmpData);
        }

        using var app = new AppController(smokeStorage);

        Application.ThreadException += (_, e) => app.Diag.RecordCrash(e.Exception, "UIThread");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                app.Diag.RecordCrash(ex, "AppDomain");
        };

        using var form = new MainForm(app, smokeTest, minimized, connectUuid, realTest);
        Application.Run(form);

        if (smokeStorage != null)
        {
            try { Directory.Delete(smokeStorage.DataDir, true); } catch { }
        }
        try { singleInstance?.ReleaseMutex(); } catch { }
        singleInstance?.Dispose();
        return Environment.ExitCode;
    }
}
