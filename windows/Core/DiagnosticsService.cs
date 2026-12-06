using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MinabOpenVPN.Core;

public sealed class DiagnosticsService
{
    private const int MaxBreadcrumbLines = 200;
    private const int MaxOpenVpnLines = 1000;

    private readonly object _lock = new();
    private readonly string _diagDir;
    private readonly List<string> _ovpnLogLines = new();

    public event Action<string>? OpenVpnLogAppended;

    public DiagnosticsService(StorageService storage)
    {
        _diagDir = Path.Combine(storage.DataDir, "diagnostics");
        Directory.CreateDirectory(_diagDir);
        try
        {
            if (File.Exists(OpenVpnLogPath))
            {
                var lines = File.ReadAllLines(OpenVpnLogPath);
                if (lines.Length > MaxOpenVpnLines)
                    lines = lines.Skip(lines.Length - MaxOpenVpnLines).ToArray();
                _ovpnLogLines.AddRange(lines);
            }
        }
        catch
        {
        }
    }

    private string CrashPath => Path.Combine(_diagDir, "crash.txt");
    private string BreadcrumbPath => Path.Combine(_diagDir, "breadcrumbs.txt");
    private string OpenVpnLogPath => Path.Combine(_diagDir, "openvpn.log");

    public bool HasSavedCrash
    {
        get
        {
            lock (_lock) return File.Exists(CrashPath) && new FileInfo(CrashPath).Length > 0;
        }
    }

    public void RecordCrash(Exception ex, string source)
    {
        lock (_lock)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] UNHANDLED ({source})");
                sb.AppendLine(ex.ToString());
                sb.AppendLine(new string('-', 60));
                File.AppendAllText(CrashPath, sb.ToString());
            }
            catch
            {
            }
        }
    }

    public void Breadcrumb(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff}  {SanitizeLine(message)}";
        lock (_lock)
        {
            try
            {
                var lines = File.Exists(BreadcrumbPath)
                    ? File.ReadAllLines(BreadcrumbPath).ToList()
                    : new List<string>();
                lines.Add(line);
                if (lines.Count > MaxBreadcrumbLines)
                    lines = lines.Skip(lines.Count - MaxBreadcrumbLines).ToList();
                File.WriteAllLines(BreadcrumbPath, lines);
            }
            catch
            {
            }
        }
    }

    public void AppendOpenVpnLog(string line)
    {
        var clean = $"{DateTime.Now:HH:mm:ss}  {SanitizeLine(line)}";
        lock (_lock)
        {
            _ovpnLogLines.Add(clean);
            if (_ovpnLogLines.Count > MaxOpenVpnLines)
                _ovpnLogLines.RemoveAt(0);
            try
            {
                File.AppendAllText(OpenVpnLogPath, clean + Environment.NewLine);
                if (new FileInfo(OpenVpnLogPath).Length > 180_000)
                    File.WriteAllLines(OpenVpnLogPath, _ovpnLogLines);
            }
            catch
            {
            }
        }
        OpenVpnLogAppended?.Invoke(clean);
    }

    public void ClearOpenVpnLog()
    {
        lock (_lock)
        {
            _ovpnLogLines.Clear();
            try { if (File.Exists(OpenVpnLogPath)) File.Delete(OpenVpnLogPath); } catch { }
        }
    }

    public void ClearAllLogs()
    {
        lock (_lock)
        {
            try { if (File.Exists(CrashPath)) File.Delete(CrashPath); } catch { }
            try { if (File.Exists(BreadcrumbPath)) File.Delete(BreadcrumbPath); } catch { }
            try { if (File.Exists(OpenVpnLogPath)) File.Delete(OpenVpnLogPath); } catch { }
            _ovpnLogLines.Clear();
        }
    }

    public string GetCrashText()
    {
        lock (_lock) return File.Exists(CrashPath) ? File.ReadAllText(CrashPath) : string.Empty;
    }

    public string GetBreadcrumbsText()
    {
        lock (_lock) return File.Exists(BreadcrumbPath) ? File.ReadAllText(BreadcrumbPath) : string.Empty;
    }

    public string GetOpenVpnLogText()
    {
        lock (_lock) return string.Join("\n", _ovpnLogLines);
    }

    public string GetSystemOverview(int profileCount, string openVpnVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"App          : {AppConstants.AppName} {AppConstants.VersionName} (Windows x64)");
        sb.AppendLine($"OS           : {RuntimeInformation.OSDescription}");
        sb.AppendLine($"Architecture : {RuntimeInformation.OSArchitecture}");
        sb.AppendLine($".NET Runtime : {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"OpenVPN Core : {openVpnVersion}");
        sb.AppendLine($"Profiles     : {profileCount}");
        sb.AppendLine($"Has Crash    : {(HasSavedCrash ? "Yes" : "No")}");
        sb.AppendLine($"Timestamp    : {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        return sb.ToString();
    }

    public string BuildFullReport(int profileCount, string openVpnVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== MINAB OPENVPN WINDOWS DIAGNOSTICS ===");
        sb.AppendLine(GetSystemOverview(profileCount, openVpnVersion));
        sb.AppendLine();
        sb.AppendLine("=== CRASHES ===");
        var c = GetCrashText();
        sb.AppendLine(string.IsNullOrWhiteSpace(c) ? "(none)" : c);
        sb.AppendLine();
        sb.AppendLine("=== APP LOG (BREADCRUMBS) ===");
        var b = GetBreadcrumbsText();
        sb.AppendLine(string.IsNullOrWhiteSpace(b) ? "(none)" : b);
        sb.AppendLine();
        sb.AppendLine("=== OPENVPN LOG ===");
        var o = GetOpenVpnLogText();
        sb.AppendLine(string.IsNullOrWhiteSpace(o) ? "(none)" : o);
        return sb.ToString();
    }

    public static string SanitizeLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return string.Empty;
        if (line.Contains("password", StringComparison.OrdinalIgnoreCase) &&
            line.Contains("MANAGEMENT:", StringComparison.OrdinalIgnoreCase))
        {
            return "[redacted management auth line]";
        }
        return line;
    }
}
