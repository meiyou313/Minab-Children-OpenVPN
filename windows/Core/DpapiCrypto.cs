using System.Security.Cryptography;
using System.Text;

namespace MinabOpenVPN.Core;

public static class DpapiCrypto
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MinabOpenVPN-DPAPI-v1");

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return string.Empty;
        if (plainText.StartsWith(Prefix, StringComparison.Ordinal))
            return plainText;
        try
        {
            var raw = Encoding.UTF8.GetBytes(plainText);
            var enc = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(enc);
        }
        catch
        {
            return plainText;
        }
    }

    public static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
            return value;
        try
        {
            var b64 = value[Prefix.Length..];
            var enc = Convert.FromBase64String(b64);
            var raw = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return string.Empty;
        }
    }
}
