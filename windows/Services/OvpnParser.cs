using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public static partial class OvpnParser
{
    private static readonly string[] InlineOpenTags =
    {
        "<ca>", "<cert>", "<key>", "<dh>", "<tls-auth>", "<tls-crypt>",
        "<tls-crypt-v2>", "<extra-certs>", "<crl-verify>", "<secret>", "<connection>"
    };

    private static readonly string[] ExportStripPrefixes =
    {
        "management", "management-client", "management-hold", "management-query-passwords",
        "management-query-proxy", "management-forget-disconnect", "management-signal",
        "machine-readable-output", "allow-recursive-routing", "windows-driver"
    };

    private static readonly string[] RuntimeStripPrefixes =
    {
        "management", "management-client", "management-hold", "management-query-passwords",
        "management-query-proxy", "management-forget-disconnect", "management-signal",
        "machine-readable-output", "windows-driver", "daemon", "log ", "log\t",
        "log-append", "writepid", "auth-user-pass"
    };

    public static VpnProfile ParseOvpn(string rawContent, string fileNameOrName)
    {
        var cleanName = Path.GetFileNameWithoutExtension(fileNameOrName).Trim();
        if (string.IsNullOrEmpty(cleanName)) cleanName = "config";

        var profile = new VpnProfile
        {
            Uuid = Guid.NewGuid().ToString(),
            Name = cleanName,
            RawOvpn = NormalizeNewlines(rawContent),
            PrimaryRemotePort = 1194,
            UseUdp = true,
            RequiresAuth = false,
            Groups = new List<string> { AppConstants.DefaultCategory }
        };

        string globalProto = string.Empty;
        int globalPort = 0;
        bool hasRemote = false;
        bool inBlock = false;

        foreach (var rawLine in profile.RawOvpn.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            if (inBlock)
            {
                if (line.StartsWith("</", StringComparison.Ordinal))
                    inBlock = false;
                continue;
            }
            if (line.StartsWith('<') && InlineOpenTags.Any(t => line.Equals(t, StringComparison.OrdinalIgnoreCase)))
            {
                inBlock = true;
                continue;
            }

            var tokens = TokenizeLine(line);
            if (tokens.Count == 0) continue;
            var cmd = tokens[0].ToLowerInvariant();

            switch (cmd)
            {
                case "proto" when tokens.Count >= 2:
                    globalProto = tokens[1].ToLowerInvariant();
                    break;
                case "port" when tokens.Count >= 2 && int.TryParse(tokens[1], out var gp):
                    globalPort = gp;
                    break;
                case "rport" when tokens.Count >= 2 && int.TryParse(tokens[1], out var rp) && globalPort == 0:
                    globalPort = rp;
                    break;
                case "auth-user-pass":
                    profile.RequiresAuth = true;
                    break;
                case "remote" when tokens.Count >= 2 && !hasRemote:
                    hasRemote = true;
                    profile.PrimaryRemoteHost = tokens[1];
                    if (tokens.Count >= 3 && int.TryParse(tokens[2], out var port))
                        profile.PrimaryRemotePort = port;
                    if (tokens.Count >= 4)
                    {
                        var rpStr = tokens[3].ToLowerInvariant();
                        profile.UseUdp = !rpStr.StartsWith("tcp", StringComparison.Ordinal);
                    }
                    break;
            }
        }

        if (globalPort > 0 && profile.PrimaryRemotePort == 1194)
            profile.PrimaryRemotePort = globalPort;

        if (!string.IsNullOrEmpty(globalProto))
        {
            // Apply global proto only when remote line did not specify one explicitly
            var hasRemoteProto = profile.RawOvpn.Split('\n')
                .Select(l => TokenizeLine(l.Trim()))
                .FirstOrDefault(t => t.Count >= 4 && t[0].Equals("remote", StringComparison.OrdinalIgnoreCase)) != null;
            if (!hasRemoteProto)
                profile.UseUdp = !globalProto.StartsWith("tcp", StringComparison.Ordinal);
        }

        if (string.IsNullOrWhiteSpace(profile.PrimaryRemoteHost) &&
            !profile.RawOvpn.Contains("remote ", StringComparison.OrdinalIgnoreCase))
        {
            profile.PrimaryRemoteHost = string.Empty;
        }

        return profile;
    }

    public static bool IsValidOvpn(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent)) return false;
        return rawContent.Contains("remote ", StringComparison.OrdinalIgnoreCase) ||
               rawContent.Contains("<connection>", StringComparison.OrdinalIgnoreCase);
    }

    public static string EndpointKey(VpnProfile profile)
    {
        var host = (profile.PrimaryRemoteHost ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(host)) return string.Empty;
        return $"{host}:{profile.PrimaryRemotePort}:{(profile.UseUdp ? "u" : "t")}";
    }

    public static List<string> AllEndpointKeys(VpnProfile profile)
    {
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddKey(string host, int port, bool useUdp)
        {
            var h = (host ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(h)) return;
            var k = $"{h}:{port}:{(useUdp ? "u" : "t")}";
            if (seen.Add(k)) keys.Add(k);
        }

        bool inBlock = false;
        string globalProto = string.Empty;
        var rawRemotes = new List<(string Host, int Port, string? Proto)>();
        foreach (var rawLine in NormalizeNewlines(profile.RawOvpn).Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                continue;
            if (inBlock)
            {
                if (line.StartsWith("</", StringComparison.Ordinal))
                    inBlock = false;
                continue;
            }
            if (line.StartsWith('<') && InlineOpenTags.Any(t => line.Equals(t, StringComparison.OrdinalIgnoreCase)))
            {
                inBlock = true;
                continue;
            }
            var tokens = TokenizeLine(line);
            if (tokens.Count == 0) continue;
            var cmd = tokens[0].ToLowerInvariant();
            if (cmd == "proto" && tokens.Count >= 2)
                globalProto = tokens[1].ToLowerInvariant();
            else if (cmd == "remote" && tokens.Count >= 2)
            {
                int p = profile.PrimaryRemotePort > 0 ? profile.PrimaryRemotePort : 1194;
                if (tokens.Count >= 3 && int.TryParse(tokens[2], out var parsedPort))
                    p = parsedPort;
                var rp = tokens.Count >= 4 ? tokens[3].ToLowerInvariant() : null;
                rawRemotes.Add((tokens[1], p, rp));
            }
        }

        foreach (var (host, port, rp) in rawRemotes)
        {
            bool udp = rp != null
                ? !rp.StartsWith("tcp", StringComparison.Ordinal)
                : (!string.IsNullOrEmpty(globalProto) ? !globalProto.StartsWith("tcp", StringComparison.Ordinal) : profile.UseUdp);
            AddKey(host, port, udp);
        }

        if (keys.Count == 0)
            AddKey(profile.PrimaryRemoteHost, profile.PrimaryRemotePort, profile.UseUdp);
        return keys;
    }

    /// <summary>
    /// Clean cross-platform .ovpn export compatible with desktop & mobile OpenVPN apps.
    /// NEVER embeds usernames or passwords.
    /// </summary>
    public static string BuildCleanExportOvpn(VpnProfile profile)
    {
        var sb = new StringBuilder();
        bool inBlock = false;
        bool sawAuthUserPass = false;

        foreach (var rawLine in NormalizeNewlines(profile.RawOvpn).Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (inBlock)
            {
                sb.AppendLine(rawLine);
                if (trimmed.StartsWith("</", StringComparison.Ordinal))
                    inBlock = false;
                continue;
            }
            if (trimmed.StartsWith('<') && InlineOpenTags.Any(t => trimmed.Equals(t, StringComparison.OrdinalIgnoreCase)))
            {
                inBlock = true;
                sb.AppendLine(rawLine);
                continue;
            }

            if (ShouldStrip(trimmed, ExportStripPrefixes))
                continue;

            var lower = trimmed.ToLowerInvariant();
            if (lower == "auth-user-pass" || lower.StartsWith("auth-user-pass ", StringComparison.Ordinal) ||
                lower.StartsWith("auth-user-pass\t", StringComparison.Ordinal))
            {
                if (!sawAuthUserPass)
                {
                    sb.AppendLine("auth-user-pass");
                    sawAuthUserPass = true;
                }
                continue;
            }

            sb.AppendLine(rawLine);
        }

        if (!sawAuthUserPass && (profile.RequiresAuth || profile.HasCredentials))
            sb.AppendLine("auth-user-pass");

        return sb.ToString();
    }

    /// <summary>
    /// Runtime .ovpn config tailored for bundled OpenVPN 2.6 + Wintun + local management interface.
    /// </summary>
    public static string BuildRuntimeOvpn(
        VpnProfile profile,
        int mgmtPort,
        string? authFilePath,
        IReadOnlyList<string>? bypassRoutes = null,
        bool includeOnlySplitTunnel = false)
    {
        var sb = new StringBuilder();
        bool inBlock = false;
        bool hasDevTun = false;
        bool hasConnectTimeout = false;
        bool hasConnectRetry = false;
        bool hasHandWindow = false;
        bool hasBlockOutsideDns = false;
        bool hasRouteNoPull = false;
        int remoteCount = 0;

        foreach (var rawLine in NormalizeNewlines(profile.RawOvpn).Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (inBlock)
            {
                sb.AppendLine(rawLine);
                if (trimmed.StartsWith("</", StringComparison.Ordinal))
                    inBlock = false;
                continue;
            }
            if (trimmed.StartsWith('<') && InlineOpenTags.Any(t => trimmed.Equals(t, StringComparison.OrdinalIgnoreCase)))
            {
                inBlock = true;
                sb.AppendLine(rawLine);
                continue;
            }

            if (ShouldStrip(trimmed, RuntimeStripPrefixes))
                continue;

            var tokens = TokenizeLine(trimmed);
            if (tokens.Count > 0)
            {
                var cmd = tokens[0].ToLowerInvariant();
                if (cmd == "dev" && tokens.Count >= 2 && tokens[1].StartsWith("tun", StringComparison.OrdinalIgnoreCase))
                    hasDevTun = true;
                else if (cmd == "connect-timeout")
                    hasConnectTimeout = true;
                else if (cmd == "connect-retry")
                    hasConnectRetry = true;
                else if (cmd == "hand-window")
                    hasHandWindow = true;
                else if (cmd == "block-outside-dns")
                    hasBlockOutsideDns = true;
                else if (cmd == "route-nopull")
                    hasRouteNoPull = true;
                else if (cmd == "remote" && tokens.Count >= 2)
                    remoteCount++;
            }

            // Strip Android persist/setenv directives not needed on Windows
            if (tokens.Count >= 2 && tokens[0].Equals("setenv", StringComparison.OrdinalIgnoreCase) &&
                tokens[1].StartsWith("IV_GUI_VER", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            sb.AppendLine(rawLine);
        }

        sb.AppendLine();
        sb.AppendLine("# Minab Windows Runtime");
        sb.AppendLine($"management 127.0.0.1 {mgmtPort}");
        sb.AppendLine("management-hold");
        sb.AppendLine("management-query-passwords");
        sb.AppendLine("windows-driver wintun");
        if (!hasDevTun)
            sb.AppendLine("dev tun");
        sb.AppendLine("auth-nocache");
        if (!hasConnectTimeout)
            sb.AppendLine("connect-timeout 8");
        if (!hasConnectRetry)
            sb.AppendLine("connect-retry 2 15");
        if (!hasHandWindow)
            sb.AppendLine(remoteCount > 1 ? "hand-window 15" : "hand-window 25");
        if (includeOnlySplitTunnel)
        {
            sb.AppendLine("pull-filter ignore \"redirect-gateway\"");
            sb.AppendLine("pull-filter ignore \"route \"");
            sb.AppendLine("pull-filter ignore \"ifconfig-ipv6\"");
            sb.AppendLine("pull-filter ignore \"route-ipv6\"");
            sb.AppendLine("route 0.0.0.0 0.0.0.0 vpn_gateway 9999");
        }
        else if (!hasBlockOutsideDns && !hasRouteNoPull)
        {
            sb.AppendLine("block-outside-dns");
        }

        if (!string.IsNullOrEmpty(authFilePath))
        {
            var escaped = authFilePath.Replace("\\", "\\\\").Replace("\"", "\\\"");
            sb.AppendLine($"auth-user-pass \"{escaped}\"");
        }
        else if (profile.RequiresAuth)
        {
            sb.AppendLine("auth-user-pass");
        }

        if (bypassRoutes != null)
        {
            foreach (var rawRoute in bypassRoutes)
            {
                var r = ToOpenVpnBypassRoute(rawRoute);
                if (r != null)
                    sb.AppendLine(r);
            }
        }

        return sb.ToString();
    }

    public static string? ToOpenVpnBypassRoute(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry)) return null;
        var clean = entry.Trim();
        if (clean.StartsWith('#')) return null;

        var slashIdx = clean.IndexOf('/');
        if (slashIdx > 0)
        {
            var ipPart = clean[..slashIdx].Trim();
            var prefixPart = clean[(slashIdx + 1)..].Trim();
            if (IPAddress.TryParse(ipPart, out var ip) &&
                ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                int.TryParse(prefixPart, out var prefix) && prefix is >= 0 and <= 32)
            {
                var maskUint = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
                var maskBytes = new[]
                {
                    (byte)((maskUint >> 24) & 0xFF),
                    (byte)((maskUint >> 16) & 0xFF),
                    (byte)((maskUint >> 8) & 0xFF),
                    (byte)(maskUint & 0xFF)
                };
                var mask = new IPAddress(maskBytes);
                return $"route {ip} {mask} net_gateway";
            }
            return null;
        }

        if (IPAddress.TryParse(clean, out var singleIp) &&
            singleIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return $"route {singleIp} 255.255.255.255 net_gateway";
        }
        return null;
    }

    private static bool ShouldStrip(string trimmedLine, string[] prefixes)
    {
        if (string.IsNullOrEmpty(trimmedLine) || trimmedLine.StartsWith('#') || trimmedLine.StartsWith(';'))
            return false;
        var lower = trimmedLine.ToLowerInvariant();
        foreach (var p in prefixes)
        {
            if (lower == p || lower.StartsWith(p + " ", StringComparison.Ordinal) ||
                lower.StartsWith(p + "\t", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeNewlines(string s) =>
        (s ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

    private static List<string> TokenizeLine(string line)
    {
        var tokens = new List<string>();
        foreach (Match m in TokenRegex().Matches(line))
        {
            if (m.Groups[1].Success)
                tokens.Add(m.Groups[1].Value);
            else if (m.Groups[2].Success)
                tokens.Add(m.Groups[2].Value);
            else
                tokens.Add(m.Value);
        }
        return tokens;
    }

    [GeneratedRegex("\"([^\"]*)\"|'([^']*)'|\\S+")]
    private static partial Regex TokenRegex();
}
