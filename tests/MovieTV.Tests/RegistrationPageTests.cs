using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Models.ViewModels;

namespace MovieTV.Tests;

/// <summary>The registration and login pages: one message per problem (hint and error never together), one shared message set, validation unchanged.</summary>
public class RegistrationPageTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public RegistrationPageTests(AppFactory f) => _f = f;

    private static readonly string[] FieldIds = { "r-name", "r-user", "r-email", "r-pass", "r-conf", "r-terms" };

    // ---- tiny HTML helpers (the markup is server-rendered, so regexes are enough)
    private static string Tag(string html, string id)
    {
        var m = Regex.Match(html, "<(?:span|input)[^>]*\\bid=\"" + id + "\"[^>]*>");
        Assert.True(m.Success, "no element with id " + id);
        return m.Value;
    }
    private static string SpanText(string html, string id)
    {
        var m = Regex.Match(html, "<span[^>]*\\bid=\"" + id + "\"[^>]*>(.*?)</span>", RegexOptions.Singleline);
        Assert.True(m.Success, "no span with id " + id);
        return WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
    }
    private static string Attr(string tag, string name)
    {
        var m = Regex.Match(tag, "\\b" + name + "=\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : "";
    }
    private static bool IsHidden(string tag) => Regex.IsMatch(tag, "\\bhidden\\b");
    private static int Count(string html, string text) => Regex.Matches(html, Regex.Escape(WebUtility.HtmlEncode(text))).Count + (WebUtility.HtmlEncode(text) == text ? 0 : Regex.Matches(html, Regex.Escape(text)).Count);

    private async Task<string> PostAsync(Dictionary<string, string> fields, HttpClient? c = null)
    {
        c ??= _f.NewClient();
        var res = await c.PostFormAsync("/Account/Register", "/Account/Register", fields);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);       // the form again, not a redirect
        return await res.Content.ReadAsStringAsync();
    }

    private static Dictionary<string, string> Fields(string user, Action<Dictionary<string, string>>? change = null)
    {
        var f = HttpHelpers.RegisterFields(user);
        change?.Invoke(f);
        return f;
    }

    // ---- first load -----------------------------------------------------------------------------------------------
    [Fact]
    public async Task First_load_shows_each_hint_and_an_empty_error()
    {
        var html = await _f.NewClient().GetStringAsync("/Account/Register");
        foreach (var f in new[] { "r-user", "r-pass" })
        {
            Assert.False(IsHidden(Tag(html, f + "-hint")), f + " hint should be visible");
            Assert.Equal("", SpanText(html, f + "-err"));
            Assert.Equal(f + "-hint", Attr(Tag(html, f), "aria-describedby"));
            Assert.Equal("false", Attr(Tag(html, f), "aria-invalid"));
        }
        Assert.Equal(1, Count(html, "3-20 letters, numbers or underscores."));
        Assert.Equal(1, Count(html, "At least 8 characters, with a letter and a number."));
        Assert.DoesNotContain("Use 3-20 letters", html.Replace("data-messages", ""), StringComparison.Ordinal.Equals(StringComparison.Ordinal) ? StringComparison.Ordinal : StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_aria_describedby_points_only_at_elements_that_exist_on_first_load_and_after_errors()
    {
        var pages = new[]
        {
            await _f.NewClient().GetStringAsync("/Account/Register"),
            await PostAsync(new() { ["Name"] = "", ["Username"] = "a b", ["Email"] = "x", ["Password"] = "1", ["Confirm"] = "2" }),
            await _f.NewClient().GetStringAsync("/Account/Login"),
        };
        foreach (var html in pages)
            foreach (Match m in Regex.Matches(html, "aria-describedby=\"([^\"]+)\""))
                foreach (var id in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    Assert.Matches("\\bid=\"" + id + "\"", html);
    }

    // ---- server-rendered errors ------------------------------------------------------------------------------------
    [Theory]
    [InlineData("r-user", "Username", "a b", AuthMessages.UserFormat)]
    [InlineData("r-user", "Username", "ab", AuthMessages.UserFormat)]
    [InlineData("r-pass", "Password", "short1", AuthMessages.PasswordShort)]
    [InlineData("r-pass", "Password", "onlyletters", AuthMessages.PasswordMix)]
    [InlineData("r-pass", "Password", "12345678", AuthMessages.PasswordMix)]
    public async Task A_field_with_an_error_hides_its_hint_and_describes_itself_by_the_error(string id, string field, string value, string message)
    {
        var html = await PostAsync(Fields("regfix_a1", f => { f[field] = value; if (field == "Password") f["Confirm"] = value; }));
        Assert.True(IsHidden(Tag(html, id + "-hint")), "the hint must be hidden while the error shows");
        Assert.Equal(message, SpanText(html, id + "-err"));
        Assert.Equal(id + "-err", Attr(Tag(html, id), "aria-describedby"));
        Assert.Equal("true", Attr(Tag(html, id), "aria-invalid"));
        Assert.Equal(1, Count(html, message));                      // said once on the page
    }

    [Fact]
    public async Task The_invalid_username_page_never_shows_hint_and_error_together_and_other_fields_keep_their_hints()
    {
        var html = await PostAsync(Fields("regfix_a2", f => f["Username"] = "bad name!"));
        Assert.True(IsHidden(Tag(html, "r-user-hint")));
        Assert.NotEqual("", SpanText(html, "r-user-err"));
        Assert.False(IsHidden(Tag(html, "r-pass-hint")));            // the password field is fine, so its hint stays
        Assert.Equal("", SpanText(html, "r-pass-err"));
    }

    [Fact]
    public async Task A_server_side_password_error_is_kept_on_the_page_and_the_password_is_never_echoed()
    {
        const string secret = "weakpassword";
        var html = await PostAsync(Fields("regfix_a3", f => { f["Password"] = secret; f["Confirm"] = "different1"; }));
        Assert.Equal(AuthMessages.PasswordMix, SpanText(html, "r-pass-err"));          // (this message used to be dropped by the server)
        Assert.Equal(AuthMessages.ConfirmMismatch, SpanText(html, "r-conf-err"));
        Assert.DoesNotContain(secret, html);
        Assert.DoesNotContain("different1", html);
        Assert.Equal("", Attr(Tag(html, "r-pass"), "value"));
        Assert.Equal("", Attr(Tag(html, "r-conf"), "value"));
    }

    [Fact]
    public async Task Each_field_reports_its_own_problem_with_the_shared_message()
    {
        var html = await PostAsync(new() { ["Name"] = "", ["Username"] = "", ["Email"] = "", ["Password"] = "", ["Confirm"] = "" });
        Assert.Equal(AuthMessages.NameRequired, SpanText(html, "r-name-err"));
        Assert.Equal(AuthMessages.UserRequired, SpanText(html, "r-user-err"));
        Assert.Equal(AuthMessages.EmailRequired, SpanText(html, "r-email-err"));
        Assert.Equal(AuthMessages.PasswordRequired, SpanText(html, "r-pass-err"));
        Assert.Equal(AuthMessages.ConfirmRequired, SpanText(html, "r-conf-err"));
        Assert.Equal(AuthMessages.TermsRequired, SpanText(html, "r-terms-err"));
        foreach (var id in FieldIds) Assert.Equal("true", Attr(Tag(html, id), "aria-invalid"));
    }

    [Fact]
    public async Task Other_validation_cases_are_unchanged()
    {
        Assert.Equal(AuthMessages.NameLength, SpanText(await PostAsync(Fields("regfix_b1", f => f["Name"] = "A")), "r-name-err"));
        Assert.Equal(AuthMessages.NameLength, SpanText(await PostAsync(Fields("regfix_b2", f => f["Name"] = new string('n', 41))), "r-name-err"));
        Assert.Equal(AuthMessages.EmailInvalid, SpanText(await PostAsync(Fields("regfix_b3", f => f["Email"] = "not-an-email")), "r-email-err"));
        Assert.Equal(AuthMessages.TermsRequired, SpanText(await PostAsync(Fields("regfix_b4", f => f.Remove("Terms"))), "r-terms-err"));
        Assert.Equal(AuthMessages.ConfirmMismatch, SpanText(await PostAsync(Fields("regfix_b5", f => f["Confirm"] = "Passw0rdOK2")), "r-conf-err"));
    }

    [Fact]
    public async Task A_valid_registration_still_succeeds_and_duplicates_are_still_refused_with_the_shared_messages()
    {
        var ok = await _f.NewClient().PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("regfix_dup"));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);

        var sameUser = await PostAsync(Fields("regfix_dup", f => f["Email"] = "other_regfix_dup@example.com"));
        Assert.Equal(AuthMessages.UserTaken, SpanText(sameUser, "r-user-err"));
        Assert.True(IsHidden(Tag(sameUser, "r-user-hint")));
        Assert.Equal(1, Count(sameUser, AuthMessages.UserTaken));

        var sameMail = await PostAsync(Fields("regfix_dup2", f => f["Email"] = "regfix_dup@example.com"));
        Assert.Contains(AuthMessages.RegistrationRefused, System.Net.WebUtility.HtmlDecode(sameMail));   // never says the address is registered
        Assert.Equal("", SpanText(sameMail, "r-email-err"));
    }

    // ---- one message set --------------------------------------------------------------------------------------------
    [Fact]
    public async Task The_page_hands_the_browser_script_exactly_the_server_message_set()
    {
        var client = _f.NewClient();
        var html = await client.GetStringAsync("/Account/Register");
        // The page loads the generated message script before the validation script that reads it.
        var messagesAt = html.IndexOf("src=\"/js/auth-messages.js\"", StringComparison.Ordinal);
        Assert.True(messagesAt >= 0 && messagesAt < html.IndexOf("/js/auth-forms.js", StringComparison.Ordinal));

        var response = await client.GetAsync("/js/auth-messages.js");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/javascript", response.Content.Headers.ContentType!.MediaType);
        var script = await response.Content.ReadAsStringAsync();
        const string prefix = "window.MTC_AUTH_MESSAGES = ";
        Assert.StartsWith(prefix, script);
        var sent = JsonSerializer.Deserialize<Dictionary<string, string>>(script[prefix.Length..].TrimEnd(';'))!;
        Assert.Equal(AuthMessages.ForScript.OrderBy(k => k.Key), sent.OrderBy(k => k.Key));
    }

    [Fact]
    public async Task The_script_has_no_second_copy_of_the_register_messages()
    {
        var js = await _f.NewClient().GetStringAsync("/js/auth-forms.js");
        foreach (var message in AuthMessages.ForScript.Values) Assert.DoesNotContain(message, js);
    }

    [Fact]
    public async Task The_script_moves_focus_only_when_a_form_is_submitted_with_a_problem()
    {
        var js = await _f.NewClient().GetStringAsync("/js/auth-forms.js");
        var calls = Regex.Matches(js, "\\.focus\\(\\)");
        Assert.Equal(2, calls.Count);                                                     // login submit, register submit
        foreach (Match m in calls)
        {
            var line = js[(js.LastIndexOf('\n', m.Index) + 1)..];
            line = line[..line.IndexOf('\n')];
            Assert.Contains("preventDefault", line);                                      // always together with blocking the submit
        }
    }

    [Fact]
    public async Task The_register_page_links_its_stylesheet_and_it_is_served()
    {
        var c = _f.NewClient();
        var html = await c.GetStringAsync("/Account/Register");
        Assert.Contains("/css/auth-forms.css", html);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/css/auth-forms.css")).StatusCode);
    }

    // ---- security ---------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Registration_and_login_still_require_the_antiforgery_token()
    {
        var res = await _f.NewClient().PostAsync("/Account/Register", new FormUrlEncodedContent(HttpHelpers.RegisterFields("regfix_csrf")));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var login = await _f.NewClient().PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = "x", ["Password"] = "y" }));
        Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
    }

    [Fact]
    public async Task The_pages_contain_no_password_or_other_members_email()
    {
        var html = await PostAsync(Fields("regfix_pii", f => f["Email"] = "bad"));
        Assert.DoesNotContain("Passw0rdOK", html);
        Assert.DoesNotContain("sample.invalid", html);
        Assert.DoesNotContain("@demo.invalid", html);
        Assert.DoesNotContain("sample.invalid", await _f.NewClient().GetStringAsync("/Account/Register"));
    }

    [Fact]
    public async Task Hostile_input_is_encoded_in_the_re_rendered_form()
    {
        // Precondition: the form must actually be RE-RENDERED, or there is no re-rendered form to inspect. The project accepts markup in a
        // display name (it is stored and encoded on output), so a registration whose only oddity is the name succeeds with a 302 and never
        // re-renders. An invalid password makes the server show the form again, echoing the other posted values back.
        var html = await PostAsync(Fields("regfix_xss", f =>
        {
            f["Name"] = "<script>alert(1)</script>";
            f["Password"] = "short1"; f["Confirm"] = "short1";
        }));
        Assert.DoesNotContain("<script>alert(1)</script>", html);                    // the security assertion, unchanged: never emitted as markup
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);              // proof the name WAS echoed (encoded), so the check above is not vacuous
    }

    // ---- login page -------------------------------------------------------------------------------------------------
    [Fact]
    public async Task The_login_page_has_no_duplicate_hint_and_error_text()
    {
        var c = _f.NewClient();
        var res = await c.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "", ["Password"] = "" });
        var html = await res.Content.ReadAsStringAsync();
        Assert.Equal(AuthMessages.LoginUserRequired, SpanText(html, "l-user-err"));
        Assert.Equal(AuthMessages.LoginPasswordRequired, SpanText(html, "l-pass-err"));
        Assert.Equal(1, Count(html, AuthMessages.LoginUserRequired));
        Assert.DoesNotContain("class=\"hint\"", html);
    }
}
