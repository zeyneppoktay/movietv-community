using System.Net;
using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>The server-rendered /Members page: buttons per viewer, labelled demo section, escaping, search and paging links.</summary>
public class MembersPageTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly MembersKit _k;
    public MembersPageTests(AppFactory f) { _f = f; _k = new MembersKit(f); }

    private static async Task<string> Page(HttpClient c, string url = "/Members")
    {
        var res = await c.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadAsStringAsync();
    }

    private static string CardFor(string html, string userName)
    {
        var m = Regex.Match(html, "<li class=\"pp-member mem-card\" data-username=\"" + Regex.Escape(userName) + "\".*?</li>", RegexOptions.Singleline);
        Assert.True(m.Success, "no card for " + userName);
        return m.Value;
    }

    [Fact]
    public async Task Anonymous_visitors_can_browse_and_see_Sign_in_to_follow_instead_of_buttons()
    {
        await _k.MemberAsync("pg_anon", true);
        var html = await Page(_f.NewClient(), "/Members?q=pg_anon");
        var card = CardFor(html, "pg_anon");
        Assert.Contains("Sign in to follow", card);
        Assert.DoesNotContain("mem-follow", card);
        Assert.Contains("/Account/Login", card);
    }

    [Fact]
    public async Task Signed_in_members_get_a_Follow_button_that_matches_their_follow_state()
    {
        var me = await _k.MemberAsync("pg_me", true);
        await _k.MemberAsync("pg_t1", true);
        await _k.MemberAsync("pg_t2", true);
        await MembersKit.Follow(me, "pg_t2");
        var html = await Page(me, "/Members?q=pg_t");
        var c1 = CardFor(html, "pg_t1");
        var c2 = CardFor(html, "pg_t2");
        Assert.Contains("aria-pressed=\"false\">Follow</button>", c1);
        Assert.Contains("data-following=\"0\"", c1);
        Assert.Contains("aria-pressed=\"true\">Unfollow</button>", c2);
        Assert.Contains("data-following=\"1\"", c2);
        Assert.DoesNotContain("Sign in to follow", html.Substring(html.IndexOf("mem-list", StringComparison.Ordinal)).Split("mem-demo")[0]);
    }

    [Fact]
    public async Task The_signed_in_member_has_no_follow_button_for_themselves()
    {
        var me = await _k.MemberAsync("pg_self", true);
        await _k.MemberAsync("pg_selfother", true);
        var html = await Page(me, "/Members?q=pg_self");
        Assert.Contains("data-username=\"pg_selfother\"", html);
        Assert.DoesNotContain("data-username=\"pg_self\"", html);
    }

    [Fact]
    public async Task Private_members_never_appear_on_the_page_for_anyone()
    {
        var other = await _k.MemberAsync("pg_seer", true);
        await _k.MemberAsync("pg_hidden", false);
        Assert.DoesNotContain("pg_hidden", await Page(_f.NewClient(), "/Members?q=pg_"));
        Assert.DoesNotContain("pg_hidden", await Page(other, "/Members?q=pg_"));
    }

    [Fact]
    public async Task The_demo_section_is_separate_labelled_and_has_no_follow_controls()
    {
        await _k.AddUserAsync("pg_fic", false, true, displayName: "Fictional Fay");
        await _k.MemberAsync("pg_realx", true);
        var html = await Page(_f.NewClient(), "/Members?q=pg_");
        var realPart = html[..html.IndexOf("id=\"mem-demo\"", StringComparison.Ordinal)];
        var demoPart = html[html.IndexOf("id=\"mem-demo\"", StringComparison.Ordinal)..];
        Assert.Contains("data-username=\"pg_realx\"", realPart);
        Assert.DoesNotContain("pg_fic", realPart);
        Assert.Contains("Demo community (fictional)", demoPart);
        Assert.Contains("cannot be followed", demoPart);
        Assert.Contains("Sample / Fictional", demoPart);
        Assert.Contains("Fictional Fay", demoPart);
        Assert.DoesNotContain("mem-follow", demoPart);
        Assert.DoesNotContain("data-username=", demoPart);
    }

    [Fact]
    public async Task The_page_is_not_empty_in_demo_mode_even_when_no_real_member_is_public()
    {
        // Demo mode seeds sample members, so the directory always has something to show, clearly labelled.
        var html = await Page(_f.NewClient(), "/Members?q=zzz_no_such_member");
        Assert.Contains("No members match your search", html);
        var html2 = await Page(_f.NewClient());
        Assert.Contains("mem-demo-list", html2);
    }

    [Fact]
    public async Task User_supplied_text_is_html_encoded_and_the_query_is_echoed_safely()
    {
        await _k.AddUserAsync("pg_xss", true, false, displayName: "<script>alert(1)</script>", bio: "<img src=x onerror=alert(2)>");
        var html = await Page(_f.NewClient(), "/Members?q=pg_xss");
        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        var echoed = await Page(_f.NewClient(), "/Members?q=" + Uri.EscapeDataString("\"><script>alert(3)</script>"));
        Assert.DoesNotContain("<script>alert(3)", echoed);
    }

    [Fact]
    public async Task Paging_links_keep_the_search_and_out_of_range_pages_render_empty_not_an_error()
    {
        for (var i = 0; i < 14; i++) await _k.MemberAsync($"pgp_{i:00}", true);
        var c = _f.NewClient();
        var p1 = await Page(c, "/Members?q=pgp_");
        Assert.Contains("href=\"/Members?page=2&amp;q=pgp_\"", p1);
        Assert.Contains("Page 1 of 2", p1);
        Assert.Contains("Page 2 of 2", await Page(c, "/Members?q=pgp_&page=2"));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Members?q=pgp_&page=999999")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Members?page=-3")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Members?page=2147483647")).StatusCode);
    }

    [Fact]
    public async Task The_page_loads_its_own_script_and_style_and_is_not_cached()
    {
        var res = await _f.NewClient().GetAsync("/Members");
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("/js/members.js", html);
        Assert.Contains("/css/members.css", html);
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? "");
        Assert.Equal(HttpStatusCode.OK, (await _f.NewClient().GetAsync("/js/members.js")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _f.NewClient().GetAsync("/css/members.css")).StatusCode);
    }

    [Fact]
    public async Task Cards_link_to_the_public_profile_which_opens_for_a_public_member()
    {
        await _k.MemberAsync("pg_link", true);
        var c = _f.NewClient();
        Assert.Contains("href=\"/u/pg_link\"", await Page(c, "/Members?q=pg_link"));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/u/pg_link")).StatusCode);
    }
}
