using System.Net;
using System.Text.RegularExpressions;

namespace Signal.Api.Services.Providers;

public static partial class ChannelLanguage
{
    private static readonly Dictionary<string, string> LanguagesByCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ar"] = "Arabic", ["br"] = "Portuguese", ["de"] = "German", ["dk"] = "Danish",
        ["en"] = "English", ["he"] = "Hebrew", ["hi"] = "Hindi",
        ["es"] = "Spanish", ["fi"] = "Finnish", ["fr"] = "French", ["gb"] = "English",
        ["gr"] = "Greek", ["hk"] = "Chinese", ["hu"] = "Hungarian", ["in"] = "Hindi",
        ["it"] = "Italian", ["jp"] = "Japanese", ["kr"] = "Korean", ["nl"] = "Dutch",
        ["no"] = "Norwegian", ["pl"] = "Polish", ["pt"] = "Portuguese", ["ro"] = "Romanian",
        ["ru"] = "Russian", ["se"] = "Swedish", ["sv"] = "Swedish", ["nb"] = "Norwegian", ["tr"] = "Turkish", ["ua"] = "Ukrainian",
        ["zh"] = "Chinese",
        ["us"] = "English", ["uk"] = "English", ["cn"] = "Chinese", ["sa"] = "Arabic"
    };

    [GeneratedRegex("^\\s*([A-Za-z]{2})\\b", RegexOptions.CultureInvariant)]
    private static partial Regex CategoryCountryPrefix();

    public static string? Resolve(string? language, string? country, string? category)
    {
        var cleaned = WebUtility.HtmlDecode(language ?? "").Trim().Trim('.', ',', ';', ':', '-', '_');
        if (cleaned.Length > 0)
        {
            var key = cleaned.ToLowerInvariant();
            if (LanguagesByCode.TryGetValue(key, out var canonical)) return canonical;
            var baseCode = Regex.Split(key, "[-_]")[0];
            if (LanguagesByCode.TryGetValue(baseCode, out canonical)) return canonical;
            if (key.Length is 2 or 3) return cleaned.ToUpperInvariant();
            return cleaned;
        }

        var region = WebUtility.HtmlDecode(country ?? "").Trim();
        if (region.Length < 2 && category is not null)
            region = CategoryCountryPrefix().Match(WebUtility.HtmlDecode(category)).Groups[1].Value;
        return LanguagesByCode.TryGetValue(region, out var inferred) ? inferred : null;
    }
}
