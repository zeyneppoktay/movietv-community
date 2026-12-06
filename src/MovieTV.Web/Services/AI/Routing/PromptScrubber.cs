using System.Text.RegularExpressions;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>
/// Data minimisation for text a member typed, applied before it can leave the server: e-mail addresses, web addresses and phone-like
/// number runs are replaced by placeholders, control characters are removed and the length is capped. Request records never carry a user
/// id or name; this covers what a person might type about themselves.
/// </summary>
public static class PromptScrubber
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);
    private static readonly Regex Email = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant, Limit);
    private static readonly Regex Url = new(@"(?:https?://|www\.)\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);
    private static readonly Regex Phone = new(@"(?<!\w)\+?\d[\d\s().\-]{6,}\d(?!\w)", RegexOptions.Compiled | RegexOptions.CultureInvariant, Limit);

    public static string Scrub(string? text, int maxLength = 1000)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var s = new string(text.Where(c => !char.IsControl(c) || c == ' ').ToArray());
        try
        {
            s = Email.Replace(s, "[email]");
            s = Url.Replace(s, "[link]");
            s = Phone.Replace(s, "[number]");
        }
        catch (RegexMatchTimeoutException) { s = "[removed]"; }
        s = s.Replace('"', '\'').Trim();
        return s.Length > maxLength ? s[..maxLength] : s;
    }
}
