using System.Text.RegularExpressions;

namespace MovieTV.Tests.Infrastructure;

public static class HttpHelpers
{
    /// <summary>Loads a page and returns its antiforgery token (the cookie half is kept by the client).</summary>
    public static async Task<string> GetTokenAsync(this HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var m = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        if (!m.Success) m = Regex.Match(html, "name=\"request-verification-token\" content=\"([^\"]+)\"");
        return m.Success ? m.Groups[1].Value : throw new InvalidOperationException("No antiforgery token on " + url);
    }

    public static async Task<HttpResponseMessage> PostFormAsync(this HttpClient client, string url, string tokenPage, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = await client.GetTokenAsync(tokenPage);
        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    public static Dictionary<string, string> RegisterFields(string user, string password = "Passw0rdOK") => new()
    {
        ["Name"] = "Test " + user,
        ["Username"] = user,
        ["Email"] = user + "@example.com",
        ["Password"] = password,
        ["Confirm"] = password,
        ["Terms"] = "true",
    };
}
