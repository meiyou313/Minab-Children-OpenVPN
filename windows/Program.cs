using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;
using MinabOpenVPN.UI;

namespace MinabOpenVPN;

internal static class Program
{
    private const string IpcPipeName = "MinabOpenVPN_IPC_v1";

    [STAThread]
    private static int Main(string[] args)
    {
        bool smokeTest = args.Any(a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool realTest = args.Any(a => a.Equals("--realtest", StringComparison.OrdinalIgnoreCase));
        string? connectUuid = null;
        var initialFiles = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("--connect", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length) connectUuid = args[++i];
                continue;
            }
            if (a.StartsWith("--", StringComparison.Ordinal)) continue;
            if (IsSupportedConfigPath(a) || File.Exists(a))
                initialFiles.Add(Path.GetFullPath(a));
        }

        Mutex? singleInstance = null;
        if (!smokeTest)
        {
            bool createdNew = false;
            singleInstance = new Mutex(true, @"Local\MinabOpenVPN_SingleInstance", out createdNew);
            if (!createdNew)
            {
                try
                {
                    if (!singleInstance.WaitOne(1800, false))
                    {
                        if (TryForwardToRunningInstance(initialFiles))
                            return 0;

                        if (initialFiles.Count == 0)
                        {
                            MessageBox.Show(
                                "Minab OpenVPN is already running (check the System Tray).",
                                AppConstants.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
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

        using var form = new MainForm(app, smokeTest, minimized, connectUuid, realTest, initialFiles);
        using var ipcCts = new CancellationTokenSource();
        if (!smokeTest)
            _ = Task.Run(() => RunIpcServerAsync(form, ipcCts.Token));

        Application.Run(form);

        try { ipcCts.Cancel(); } catch { }
        if (smokeStorage != null)
        {
            try { Directory.Delete(smokeStorage.DataDir, true); } catch { }
        }
        try { singleInstance?.ReleaseMutex(); } catch { }
        singleInstance?.Dispose();
        return Environment.ExitCode;
    }

    private static bool IsSupportedConfigPath(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".ovpn", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".conf", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryForwardToRunningInstance(IReadOnlyList<string> files)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", IpcPipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            if (files.Count == 0)
            {
                writer.WriteLine("SHOW");
            }
            else
            {
                foreach (var f in files)
                    writer.WriteLine("OPEN|" + f);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task RunIpcServerAsync(MainForm form, CancellationToken ct)
    {
        PipeSecurity? security = null;
        try
        {
            var userSid = WindowsIdentity.GetCurrent().User;
            if (userSid != null)
            {
                security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(
                    userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
        }
        catch { security = null; }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = security != null
                    ? NamedPipeServerStreamAcl.Create(
                        IpcPipeName, PipeDirection.In, 4,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security)
                    : new NamedPipeServerStream(
                        IpcPipeName, PipeDirection.In, 4,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var openFiles = new List<string>();
                bool showRequested = false;
                while (await reader.ReadLineAsync(ct) is { } line)
                {
                    if (line == "SHOW")
                        showRequested = true;
                    else if (line.StartsWith("OPEN|", StringComparison.Ordinal))
                    {
                        var path = line["OPEN|".Length..].Trim();
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                            openFiles.Add(path);
                    }
                }

                if (!form.IsDisposed)
                {
                    if (openFiles.Count > 0)
                        form.BeginInvoke(() => form.QueueExternalFiles(openFiles));
                    else if (showRequested)
                        form.BeginInvoke(form.ShowAndFocus);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct);
            }
        }
    }
}
