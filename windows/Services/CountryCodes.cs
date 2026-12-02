using System.Text.RegularExpressions;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

/// <summary>
/// Port of Android CountryCodes.java + FlagHelper.kt + MinabServerCountry.kt.
/// Resolves 141+ country names and vector SVG flag codes.
/// </summary>
public static class CountryCodes
{
    public static readonly IReadOnlyDictionary<string, string> Names =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["us"] = "United States", ["gb"] = "United Kingdom", ["uk"] = "United Kingdom",
            ["de"] = "Germany", ["nl"] = "Netherlands", ["fr"] = "France",
            ["ca"] = "Canada", ["au"] = "Australia", ["jp"] = "Japan",
            ["cn"] = "China", ["kr"] = "South Korea", ["sg"] = "Singapore",
            ["in"] = "India", ["br"] = "Brazil", ["mx"] = "Mexico",
            ["es"] = "Spain", ["it"] = "Italy", ["se"] = "Sweden",
            ["no"] = "Norway", ["fi"] = "Finland", ["dk"] = "Denmark",
            ["pl"] = "Poland", ["cz"] = "Czechia", ["at"] = "Austria",
            ["ch"] = "Switzerland", ["be"] = "Belgium", ["ie"] = "Ireland",
            ["pt"] = "Portugal", ["gr"] = "Greece", ["tr"] = "Turkey",
            ["il"] = "Israel", ["ae"] = "UAE", ["sa"] = "Saudi Arabia",
            ["za"] = "South Africa", ["eg"] = "Egypt", ["ng"] = "Nigeria",
            ["ke"] = "Kenya", ["ru"] = "Russia", ["ua"] = "Ukraine",
            ["ro"] = "Romania", ["hu"] = "Hungary", ["hr"] = "Croatia",
            ["rs"] = "Serbia", ["bg"] = "Bulgaria", ["lt"] = "Lithuania",
            ["lv"] = "Latvia", ["ee"] = "Estonia", ["is"] = "Iceland",
            ["nz"] = "New Zealand", ["hk"] = "Hong Kong", ["tw"] = "Taiwan",
            ["th"] = "Thailand", ["vn"] = "Vietnam", ["my"] = "Malaysia",
            ["id"] = "Indonesia", ["ph"] = "Philippines", ["pk"] = "Pakistan",
            ["bd"] = "Bangladesh", ["lk"] = "Sri Lanka", ["np"] = "Nepal",
            ["kz"] = "Kazakhstan", ["uz"] = "Uzbekistan", ["ge"] = "Georgia",
            ["am"] = "Armenia", ["az"] = "Azerbaijan", ["ir"] = "Iran",
            ["iq"] = "Iraq", ["jo"] = "Jordan", ["lb"] = "Lebanon",
            ["qa"] = "Qatar", ["kw"] = "Kuwait", ["bh"] = "Bahrain",
            ["om"] = "Oman", ["ye"] = "Yemen", ["cl"] = "Chile",
            ["ar"] = "Argentina", ["co"] = "Colombia", ["pe"] = "Peru",
            ["ve"] = "Venezuela", ["uy"] = "Uruguay", ["py"] = "Paraguay",
            ["bo"] = "Bolivia", ["ec"] = "Ecuador", ["cr"] = "Costa Rica",
            ["pa"] = "Panama", ["do"] = "Dominican Republic", ["pr"] = "Puerto Rico",
            ["jm"] = "Jamaica", ["tt"] = "Trinidad and Tobago", ["bs"] = "Bahamas",
            ["bb"] = "Barbados", ["gt"] = "Guatemala", ["hn"] = "Honduras",
            ["sv"] = "El Salvador", ["ni"] = "Nicaragua", ["cu"] = "Cuba",
            ["ht"] = "Haiti", ["gy"] = "Guyana", ["sr"] = "Suriname",
            ["fk"] = "Falkland Islands", ["gl"] = "Greenland", ["fo"] = "Faroe Islands",
            ["lu"] = "Luxembourg", ["mc"] = "Monaco", ["mt"] = "Malta",
            ["cy"] = "Cyprus", ["al"] = "Albania", ["ba"] = "Bosnia and Herzegovina",
            ["mk"] = "North Macedonia", ["me"] = "Montenegro", ["xk"] = "Kosovo",
            ["md"] = "Moldova", ["by"] = "Belarus", ["sk"] = "Slovakia",
            ["si"] = "Slovenia", ["dz"] = "Algeria", ["ma"] = "Morocco",
            ["tn"] = "Tunisia", ["ly"] = "Libya", ["sd"] = "Sudan",
            ["et"] = "Ethiopia", ["gh"] = "Ghana", ["ci"] = "Ivory Coast",
            ["sn"] = "Senegal", ["cm"] = "Cameroon", ["ao"] = "Angola",
            ["zm"] = "Zambia", ["zw"] = "Zimbabwe", ["mz"] = "Mozambique",
            ["mg"] = "Madagascar", ["mu"] = "Mauritius", ["sc"] = "Seychelles",
            ["mv"] = "Maldives", ["bn"] = "Brunei", ["kh"] = "Cambodia",
            ["la"] = "Laos", ["mm"] = "Myanmar", ["mn"] = "Mongolia",
            ["kg"] = "Kyrgyzstan", ["tj"] = "Tajikistan", ["tm"] = "Turkmenistan",
            ["af"] = "Afghanistan"
        };

    private static readonly Dictionary<string, string> NameToCode;

    private static readonly string[] SafePrefixCodes =
    {
        "us", "uk", "gb", "de", "nl", "fr", "ca", "jp", "sg", "ch", "se", "no",
        "fi", "dk", "pl", "ro", "it", "es", "au", "tr", "ru", "ua", "at", "be",
        "cz", "ie", "hk", "tw", "kr", "br", "mx", "ae", "ir", "il", "gr", "pt"
    };

    static CountryCodes()
    {
        NameToCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, name) in Names)
        {
            var iconCode = code == "uk" ? "gb" : code;
            NameToCode[code] = iconCode;
            NameToCode[name.ToLowerInvariant()] = iconCode;
        }
        NameToCode["united states of america"] = "us";
        NameToCode["usa"] = "us";
        NameToCode["great britain"] = "gb";
        NameToCode["england"] = "gb";
        NameToCode["holland"] = "nl";
        NameToCode["south korea"] = "kr";
        NameToCode["korea"] = "kr";
        NameToCode["turkiye"] = "tr";
        NameToCode["united arab emirates"] = "ae";
        NameToCode["czech republic"] = "cz";
        NameToCode["czechia"] = "cz";
        NameToCode["russian federation"] = "ru";
    }

    public static bool IsKnownCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) && Names.ContainsKey(code.Trim().ToLowerInvariant());

    public static string? NameForCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return code;
        var key = code.Trim().ToLowerInvariant();
        return Names.TryGetValue(key, out var name) ? name : code.Trim().ToUpperInvariant();
    }

    public static string FlagCodeForCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return string.Empty;
        var key = category.Trim().ToLowerInvariant();
        if (key == "uncategorized") return string.Empty;
        return NameToCode.TryGetValue(key, out var code) ? code : "globe";
    }

    public static string FlagCodeForCountryCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;
        return NameToCode.TryGetValue(code.Trim().ToLowerInvariant(), out var resolved)
            ? resolved
            : string.Empty;
    }

    public static string FlagCodeForProfile(VpnProfile profile)
    {
        // 1. Detected country code from GeoIP
        if (!string.IsNullOrWhiteSpace(profile.DetectedCountryCode))
        {
            var direct = FlagCodeForCountryCode(profile.DetectedCountryCode);
            if (!string.IsNullOrEmpty(direct)) return direct;
        }

        // 2. Emoji flag or long country name in profile name/host
        var emoji = ExtractFlagEmojiCode(profile.Name) ?? ExtractFlagEmojiCode(profile.PrimaryRemoteHost);
        if (emoji != null && NameToCode.TryGetValue(emoji, out var eCode)) return eCode;

        var longName = ScanLongCountryName(profile.Name) ?? ScanLongCountryName(profile.PrimaryRemoteHost);
        if (longName != null) return longName;

        // 3. Conservative unambiguous 2-letter token in name/host (us-free..., de1..., jp-...)
        var tokenCode = ScanSafeCodeToken(profile.Name) ?? ScanSafeCodeToken(profile.PrimaryRemoteHost);
        if (tokenCode != null) return tokenCode;

        // 4. Assigned category fallback if it's a known country
        if (!string.IsNullOrWhiteSpace(profile.Category) &&
            !profile.Category.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase))
        {
            if (NameToCode.TryGetValue(profile.Category.Trim().ToLowerInvariant(), out var catCode))
                return catCode;
        }

        return "globe";
    }

    public static string? GuessOfflineCountryName(string? name, string? host)
    {
        var emoji = ExtractFlagEmojiCode(name) ?? ExtractFlagEmojiCode(host);
        if (emoji != null && IsKnownCode(emoji)) return NameForCode(emoji);

        var longCode = ScanLongCountryName(name) ?? ScanLongCountryName(host);
        if (longCode != null) return NameForCode(longCode);

        var token = ScanSafeCodeToken(name) ?? ScanSafeCodeToken(host);
        if (token != null) return NameForCode(token);
        return null;
    }

    private static string? ScanLongCountryName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var norm = Regex.Replace(raw.ToLowerInvariant(), "[^a-z]+", " ").Trim();
        foreach (var (k, v) in NameToCode)
        {
            if (k.Length <= 2) continue;
            if (Regex.IsMatch(norm, $@"(?:^|\s){Regex.Escape(k)}(?:$|\s)"))
                return v;
        }
        return null;
    }

    private static string? ScanSafeCodeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var lower = raw.ToLowerInvariant();
        foreach (Match m in Regex.Matches(lower, @"(?:^|[^a-z])([a-z]{2})(?:$|[^a-z])"))
        {
            var tok = m.Groups[1].Value;
            if (SafePrefixCodes.Contains(tok))
                return tok == "uk" ? "gb" : tok;
        }
        return null;
    }

    private static string? ExtractFlagEmojiCode(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        for (int i = 0; i < raw.Length; i += char.IsSurrogatePair(raw, i) ? 2 : 1)
        {
            int cp1 = char.ConvertToUtf32(raw, i);
            if (cp1 is < 0x1F1E6 or > 0x1F1FF) continue;
            int nextIdx = i + (char.IsSurrogatePair(raw, i) ? 2 : 1);
            if (nextIdx >= raw.Length) break;
            int cp2 = char.ConvertToUtf32(raw, nextIdx);
            if (cp2 is >= 0x1F1E6 and <= 0x1F1FF)
            {
                char c1 = (char)('a' + (cp1 - 0x1F1E6));
                char c2 = (char)('a' + (cp2 - 0x1F1E6));
                return new string(new[] { c1, c2 });
            }
        }
        return null;
    }
}
