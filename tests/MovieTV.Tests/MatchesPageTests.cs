using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Models.Matching;
using MovieTV.Web.Services.Matching;

namespace MovieTV.Tests;

public class MatchesPageTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public MatchesPageTests(AppFactory f) => _f = f;

    private static MatchingKit.R[] Mine() => [MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4), MatchingKit.Movie(MatchingKit.Parasite, 2)];

    // ------------------------------------------------------------------ the page
    [Fact]
    public async Task An_opted_in_member_gets_the_matches_page_with_the_script_and_the_demo_section()
    {
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mpg_on"), true, true, Mine());
        var res = await c.GetAsync("/Matches");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("no-store", res.Headers.CacheControl!.ToString());
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("data-eligible=\"1\"", html);
        Assert.Contains("/js/matches.js", html);
        Assert.Contains("/css/matches.css", html);
        Assert.Contains("Demo community (fictional)", html);
        Assert.Contains("at least 3 titles", html);
        Assert.DoesNotContain("id=\"mt-optin\"", html);
    }

    [Fact]
    public async Task A_member_who_has_not_opted_in_gets_a_prompt_with_a_link_to_settings_and_no_matching_script()
    {
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mpg_off"), true, false, Mine());
        var html = await (await c.GetAsync("/Matches")).Content.ReadAsStringAsync();
        Assert.Contains("data-eligible=\"0\"", html);
        Assert.Contains("id=\"mt-optin\"", html);
        Assert.Contains("href=\"/Profile/Settings\"", html);
        Assert.DoesNotContain("/js/matches.js", html);
        Assert.DoesNotContain("id=\"mt-list\"", html);
    }

    [Fact]
    public async Task The_page_never_contains_other_members_or_star_values()
    {
        var other = MatchingKit.Uniq("mpg_x");
        await MatchingKit.AddMember(_f, other, true, true, false, Mine());
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mpg_xv"), true, true, Mine());
        var html = await (await c.GetAsync("/Matches")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(other, html);        // the list is loaded by the API, the HTML shell holds no member data
        Assert.DoesNotContain("★", html);
    }

    [Fact]
    public async Task The_script_writes_text_with_textContent_and_never_innerHTML()
    {
        var js = await _f.NewClient().GetStringAsync("/js/matches.js");
        Assert.DoesNotContain("innerHTML", js);
        Assert.DoesNotContain("insertAdjacentHTML", js);
        Assert.Contains("textContent", js);
        Assert.Contains("/api/matches", js);
    }

    // ------------------------------------------------------------------ the badge partial
    private async Task<string> Badge(string? viewerId, string target)
    {
        using var scope = _f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var http = new DefaultHttpContext { RequestServices = sp };
        if (viewerId is not null) http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, viewerId)], "test"));
        var engine = sp.GetRequiredService<ICompositeViewEngine>();
        var view = engine.GetView(null, "~/Views/Matches/_MatchBadge.cshtml", false).View;
        var viewData = new ViewDataDictionary<string>(new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = target };
        using var sw = new StringWriter();
        var ctx = new ViewContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), view, viewData,
            new TempDataDictionary(http, sp.GetRequiredService<ITempDataProvider>()), sw, new HtmlHelperOptions());
        await view.RenderAsync(ctx);
        return sw.ToString().Trim();
    }

    [Fact]
    public async Task The_badge_shows_the_percentage_for_an_eligible_pair()
    {
        var other = MatchingKit.Uniq("mbg_ok");
        await MatchingKit.AddMember(_f, other, true, true, false, Mine());
        var (_, me) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mbg_okv"), true, true, Mine());
        var html = await Badge(me, other);
        Assert.Contains("60% match", html);
        Assert.Contains("id=\"match-badge\"", html);
        Assert.DoesNotContain("Not enough data", html);
    }

    [Fact]
    public async Task The_badge_says_not_enough_data_below_three_shared_titles()
    {
        var other = MatchingKit.Uniq("mbg_few");
        await MatchingKit.AddMember(_f, other, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4));
        var (_, me) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mbg_fewv"), true, true, Mine());
        var html = await Badge(me, other);
        Assert.Contains("Not enough data", html);
        Assert.DoesNotContain("% match", html);
    }

    [Fact]
    public async Task The_badge_renders_nothing_when_matching_does_not_apply()
    {
        var optedIn = MatchingKit.Uniq("mbg_n_on"); var off = MatchingKit.Uniq("mbg_n_off"); var priv = MatchingKit.Uniq("mbg_n_priv");
        await MatchingKit.AddMember(_f, optedIn, true, true, false, Mine());
        await MatchingKit.AddMember(_f, off, true, false, false, Mine());
        await MatchingKit.AddMember(_f, priv, false, true, false, Mine());
        var viewerName = MatchingKit.Uniq("mbg_n_v");
        var (_, me) = await MatchingKit.Viewer(_f, viewerName, true, true, Mine());
        var (_, notOptedIn) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mbg_n_vo"), true, false, Mine());

        Assert.Equal("", await Badge(null, optedIn));                 // anonymous visitor
        Assert.Equal("", await Badge(notOptedIn, optedIn));           // viewer did not opt in
        Assert.Equal("", await Badge(me, off));                       // target did not opt in
        Assert.Equal("", await Badge(me, priv));                      // target is private
        Assert.Equal("", await Badge(me, viewerName));                // yourself
        Assert.Equal("", await Badge(me, "no_such_member_qq"));       // unknown
        Assert.Equal("", await Badge(me, ""));
    }

    [Fact]
    public async Task The_badge_is_hidden_for_blocked_pairs_and_shows_no_star_values()
    {
        var blocked = MatchingKit.Uniq("mbg_bl");
        var blockedId = await MatchingKit.AddMember(_f, blocked, true, true, false, Mine());
        var (_, me) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mbg_blv"), true, true, Mine());
        Assert.Contains("match", await Badge(me, blocked));
        await MatchingKit.Block(_f, blockedId, me);
        Assert.Equal("", await Badge(me, blocked));
    }
}

/// <summary>The service itself: sample (demo) viewers and the rules that are easiest to prove without HTTP.</summary>
public class MatchingServiceTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public MatchingServiceTests(AppFactory f) => _f = f;

    private static MatchingKit.R[] Mine() => [MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4), MatchingKit.Movie(MatchingKit.Parasite, 2)];

    private async Task<T> WithService<T>(Func<IMatchingService, Task<T>> body)
    {
        using var scope = _f.Services.CreateScope();
        return await body(scope.ServiceProvider.GetRequiredService<IMatchingService>());
    }

    [Fact]
    public async Task A_sample_viewer_is_compared_only_with_other_sample_members_never_with_real_ones()
    {
        var real = MatchingKit.Uniq("msv_real"); var demoOther = MatchingKit.Uniq("msv_dem");
        await MatchingKit.AddMember(_f, real, true, true, false, Mine());
        await MatchingKit.AddMember(_f, demoOther, true, true, true, Mine());
        var sampleViewer = await MatchingKit.AddMember(_f, MatchingKit.Uniq("msv_me"), true, false, true, Mine());

        var page = await WithService(s => s.GetMatchesAsync(sampleViewer, 1, 50));
        Assert.True(page.ViewerEligible);                       // sample members count as opted in
        Assert.Empty(page.Items);                               // no real member is ever matched with a demo identity
        Assert.Contains(page.Demo, d => d.UserName == demoOther);
        Assert.DoesNotContain(page.Demo, d => d.UserName == real);
        Assert.All(page.Demo, d => Assert.True(d.IsSample));

        Assert.Equal(MatchOutcome.NotFound, (await WithService(s => s.GetMatchWithAsync(sampleViewer, real))).Outcome);
        Assert.Equal(MatchOutcome.Ok, (await WithService(s => s.GetMatchWithAsync(sampleViewer, demoOther))).Outcome);
    }

    [Fact]
    public async Task A_sample_viewer_does_not_appear_in_any_real_members_matches()
    {
        var sampleViewerName = MatchingKit.Uniq("msv_inv");
        await MatchingKit.AddMember(_f, sampleViewerName, true, true, true, Mine());
        var realViewer = await MatchingKit.AddMember(_f, MatchingKit.Uniq("msv_rv"), true, true, false, Mine());
        var page = await WithService(s => s.GetMatchesAsync(realViewer, 1, 50));
        Assert.DoesNotContain(page.Items, m => m.UserName == sampleViewerName);
        Assert.Contains(page.Demo, m => m.UserName == sampleViewerName);        // only in the labelled demo section
    }

    [Fact]
    public async Task Missing_empty_or_unknown_viewers_get_nothing()
    {
        foreach (var id in new[] { "", "  ", "no-such-user-id" })
        {
            var page = await WithService(s => s.GetMatchesAsync(id, 1, 10));
            Assert.False(page.ViewerEligible);
            Assert.Empty(page.Items); Assert.Empty(page.Demo);
        }
        var lookup = await WithService(s => s.GetMatchWithAsync("", "anyone"));
        Assert.Equal(MatchOutcome.NotFound, lookup.Outcome);
        Assert.False(await WithService(s => s.IsViewerEligibleAsync("no-such-user-id")));
    }

    [Fact]
    public async Task A_viewer_with_no_ratings_has_no_matches_and_an_eligible_target_reads_not_enough_data()
    {
        var other = MatchingKit.Uniq("msv_nr");
        await MatchingKit.AddMember(_f, other, true, true, false, Mine());
        var viewer = await MatchingKit.AddMember(_f, MatchingKit.Uniq("msv_nrv"), true, true, false);
        var page = await WithService(s => s.GetMatchesAsync(viewer, 1, 10));
        Assert.True(page.ViewerEligible);
        Assert.DoesNotContain(page.Items, m => m.UserName == other);
        var one = await WithService(s => s.GetMatchWithAsync(viewer, other));
        Assert.Equal(MatchOutcome.Ok, one.Outcome);
        Assert.Null(one.Match!.Percent);
        Assert.Equal("Not enough data", one.Match.Label);
        Assert.Equal(0, one.Match.SharedCount);
    }

    [Fact]
    public async Task Unknown_titles_fall_back_to_a_placeholder_name_instead_of_failing()
    {
        // Ids that are not in the sample catalog and were never saved or reviewed by anyone.
        var odd = new[] { MatchingKit.Movie(8_800_001, 5), MatchingKit.Movie(8_800_002, 4), MatchingKit.Movie(8_800_003, 2) };
        var other = MatchingKit.Uniq("msv_odd");
        await MatchingKit.AddMember(_f, other, true, true, false, odd);
        var viewer = await MatchingKit.AddMember(_f, MatchingKit.Uniq("msv_oddv"), true, true, false, odd);
        var one = await WithService(s => s.GetMatchWithAsync(viewer, other));
        Assert.Equal(60, one.Match!.Percent);
        Assert.Equal(new[] { "Title #8800001", "Title #8800002", "Title #8800003" }, one.Match.SharedTitles.Select(t => t.Title).ToArray());
    }
}
