using System.Globalization;
using System.Net;
using System.Text;

namespace Signal.Api.Services.Providers;

public static class ChannelSearch
{
    public static string Normalize(string value)
    {
        var decoded = WebUtility.HtmlDecode(value).Replace('ı', 'i').Replace('ß', 's');
        var decomposed = decoded.Normalize(NormalizationForm.FormD);
        var output = new StringBuilder(decomposed.Length);
        var previousWasSpace = true;
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(character))
            {
                output.Append(char.ToLowerInvariant(character));
                previousWasSpace = false;
            }
            else if (!previousWasSpace)
            {
                output.Append(' ');
                previousWasSpace = true;
            }
        }
        return output.ToString().Trim();
    }
}
