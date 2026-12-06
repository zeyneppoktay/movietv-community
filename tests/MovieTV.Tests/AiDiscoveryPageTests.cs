using System.Net;
using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>The AI Discovery page shell: public, original prototype layout, navigation that now resolves, and the script contracts.</summary>
public class AiDiscoveryPageTests : IClassFixture<TmdbConfiguredFactory>, IClassFixture<AppFactory>
{
    private readonly TmdbConfiguredFactory _live;
    private readonly AppFactory _noToken;
    public AiDiscoveryPageTests(TmdbConfiguredFactory live, AppFactory noToken) { _live = live; _noToken = noToken; }

    private static int Count(string html, string pattern) => Regex.Matches(html, pattern).Count;

    [Fact]
    public async Task The_page_is_public_and_has_the_project2_prompt_layout()
    {
        var c = _live.NewClient();
        var res = await c.GetAsync("/AIDiscovery");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                    // visitors can read it; the API enforces login
        var html = await res.Content.ReadAsStringAsync();

        Assert.Contains("class=\"hero\"", html);
        Assert.Contains("Tell us how you feel.", html);
        Assert.Contains("class=\"prompt-card\"", html);
        Assert.Contains("id=\"mood-form\"", html);
        Assert.Contains("id=\"prompt\" maxlength=\"400\"", html);
        Assert.Contains("<label for=\"prompt\" class=\"sr-only\">", html);   // the box has a label
        Assert.Equal(3, Count(html, "<button type=\"button\" data-type=\""));   // Movies + TV, Movies, TV series
        Assert.Equal(9, Count(html, "data-phrase=\""));                          // mood chips
        Assert.Equal(6, Count(html, "class=\"example\""));                       // example prompts
        Assert.Matches("id=\"hide-seen\"[^>]*checked", html);                    // unseen titles only, on by default
        Assert.Contains("id=\"res-region\" aria-busy=\"false\"", html);          // results area with a busy state
        Assert.Contains("id=\"res-error\" role=\"alert\"", html);                // error state
        Assert.Contains("id=\"res-empty\"", html);                               // empty state
        Assert.Contains("id=\"prompt-error\" class=\"err\" role=\"alert\"", html);  // validation message
    }

    [Fact]
    public async Task The_top_note_says_once_and_plainly_that_this_is_a_demo_that_matches_keywords_and_does_not_understand_moods()
    {
        var html = await _live.NewClient().GetStringAsync("/AIDiscovery");
        var note = Regex.Match(html, "<p class=\"note sim\">.*?</p>", RegexOptions.Singleline).Value;

        Assert.Contains("<b>Demo AI (rule-based mock, no language model).</b>", note);
        Assert.Equal(1, Count(html, "Demo AI \\(rule-based mock"));                       // the provider label appears once, not repeated
        Assert.DoesNotContain("Demo AI. Demo AI", html);
        Assert.Contains("looks for a few keywords", note);                                // what it actually does
        Assert.Contains("maps them to genres", note);
        Assert.Contains("does not understand moods or full sentences", note);             // the limitation, stated explicitly
        Assert.Contains("match scores come from fixed rules", note);
        Assert.Contains("Titles, posters and ratings come from TMDB", note);
        Assert.DoesNotContain("trained model", note);
    }

    [Fact]
    public async Task The_provider_badge_is_the_single_visible_label_and_the_description_is_only_a_tooltip()
    {
        var common = await _live.NewClient().GetStringAsync("/js/ai-common.js");
        var line = Regex.Match(common, "AI\\.providerLine = \\(p\\) =>.*?;\\r?\\n", RegexOptions.Singleline).Value;
        Assert.NotEmpty(line);
        Assert.Contains("title=\"${esc(p.label)}\"", line);                                   // the full description is a tooltip...
        Assert.Contains("esc(p.isMock ? \"Demo AI\" : p.label)", line);                       // ...the visible text is "Demo AI" (or a real provider's name)
        Assert.DoesNotContain("small muted", line);                                           // no second, repeated label next to the badge
        Assert.Equal(1, Count(line, "<span"));                                                // one element only
        Assert.DoesNotContain("rule-based mock", line);                                       // the technical wording lives in the top note, not here
    }

    [Fact]
    public async Task The_scripts_never_claim_that_the_demo_provider_understands_the_request()
    {
        var c = _live.NewClient();
        var common = await c.GetStringAsync("/js/ai-common.js");
        Assert.Contains("isMock ? \"Matched by fixed rules\" : \"Understood\"", common);       // only a real provider "understands"
        Assert.Contains("AI.understood(d.interpretation, d.provider.isMock)", await c.GetStringAsync("/js/ai-mood.js"));
    }

    // ---- regression: no stale skeletons and no empty request bar after loading ends -----------------------------------
    [Fact]
    public async Task The_results_grid_is_emptied_whenever_an_error_or_empty_state_is_shown()
    {
        var js = await _live.NewClient().GetStringAsync("/js/ai-mood.js");
        var show = Regex.Match(js, "function show\\(state\\) \\{.*?\\n  \\}", RegexOptions.Singleline).Value;
        Assert.NotEmpty(show);
        Assert.Matches("if \\(state === \"empty\" \\|\\| state === \"error\"\\) R\\.grid\\.innerHTML = \"\";", show);   // skeleton placeholders are removed, not just hidden
        Assert.Contains("R.grid.hidden = !(state === \"loading\" || state === \"list\")", show);

        // the skeletons are only ever created while loading, and every end of loading goes through show()
        Assert.Equal(1, Count(js, "C\\.skeletons\\("));
        Assert.Contains("show(\"loading\")", js);
        foreach (var state in new[] { "list", "empty", "error" }) Assert.Contains($"show(\"{state}\")", js);
    }

    [Fact]
    public async Task The_request_echo_box_is_hidden_unless_it_has_text_to_show()
    {
        var c = _live.NewClient();
        var html = await c.GetStringAsync("/AIDiscovery");
        Assert.Contains("<div class=\"prompt-echo\" id=\"res-echo\" hidden></div>", html);       // hidden from the start

        var js = await c.GetStringAsync("/js/ai-mood.js");
        var reset = Regex.Match(js, "function resetNotes\\(\\) \\{.*?\\n  \\}", RegexOptions.Singleline).Value;
        Assert.Contains("R.echo.innerHTML = \"\"; R.echo.hidden = true;", reset);                // cleared AND hidden together (this left an empty bar before)
        var echo = Regex.Match(js, "function echo\\(payload\\) \\{.*?\\n  \\}", RegexOptions.Singleline).Value;
        Assert.Contains("R.echo.hidden = !prompt;", echo);                                       // visible only when there is a prompt to show
        Assert.Contains("if (!prompt) { R.echo.innerHTML = \"\"; return; }", echo);
        Assert.Contains("showError(message) {\n    resetNotes();", js.Replace("\r\n", "\n"));    // the error state starts from a clean, hidden echo

        // the hidden attribute really hides the box: the global rule must keep beating .prompt-echo { display: flex }
        var css = await c.GetStringAsync("/css/base.css");
        Assert.Contains("[hidden] { display: none !important; }", css);
        Assert.Contains(".prompt-echo { display: flex;", await c.GetStringAsync("/css/components.css"));
    }

    [Fact]
    public async Task The_navigation_link_to_ai_discovery_now_resolves()
    {
        var home = await _live.NewClient().GetStringAsync("/");
        Assert.True(Count(home, "href=\"/AIDiscovery\"") >= 2, "header and footer links should both point at /AIDiscovery");   // was an empty href before

        var page = await _live.NewClient().GetStringAsync("/AIDiscovery");
        Assert.Matches("<a[^>]*data-nav=\"ai\"[^>]*aria-current=\"page\"", page);   // the header link is marked as the current page
        var tabs = Regex.Match(page, "<nav class=\"subnav ai-nav\".*?</nav>", RegexOptions.Singleline).Value;
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery\")(?=[^>]*aria-current=\"page\")[^>]*>Mood</a>", tabs);   // the Mood tab links to the page and is current
        Assert.Equal(0, Count(page, "class=\"tab-soon\" aria-disabled=\"true\""));  // all four tabs are built: none is shown disabled
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/ForYou\")[^>]*>For you</a>", tabs);   // For you is built: a real link to its own page
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/Compare\")[^>]*>Compare</a>", tabs);   // and so is Compare
    }

    [Fact]
    public async Task Only_the_tabs_that_are_built_are_links()
    {
        var html = await _live.NewClient().GetStringAsync("/AIDiscovery");
        var nav = Regex.Match(html, "<nav class=\"subnav ai-nav\".*?</nav>", RegexOptions.Singleline).Value;
        Assert.Equal(4, Count(nav, "<a "));   // Mood, For you, Compare and Chat are all links
        Assert.Contains("For you", nav); Assert.Contains("Compare", nav); Assert.Contains("Chat", nav);
    }

    [Fact]
    public async Task Visitors_are_told_they_will_be_asked_to_log_in_and_members_are_not()
    {
        Assert.Contains("You will be asked to log in first", await _live.NewClient().GetStringAsync("/AIDiscovery"));

        var member = await Api.UserAsync(_live, AiApi.NewUser());
        Assert.DoesNotContain("You will be asked to log in first", await member.GetStringAsync("/AIDiscovery"));
    }

    [Fact]
    public async Task The_sample_notice_appears_only_in_sample_mode()
    {
        var sample = await _noToken.NewClient().GetStringAsync("/AIDiscovery");
        Assert.Contains("source-note is-sample", sample);
        Assert.Contains("only 11 sample titles", sample);

        var live = await _live.NewClient().GetStringAsync("/AIDiscovery");
        Assert.DoesNotContain("Sample data: no TMDB", live);
        Assert.DoesNotContain("source-note is-sample", live);
    }

    [Fact]
    public async Task The_scripts_load_in_order_and_wire_the_api_the_login_prompt_and_the_watchlist_buttons()
    {
        var c = _live.NewClient();
        var html = await c.GetStringAsync("/AIDiscovery");
        var order = new[] { "/js/site.js", "/js/watchlist.js", "/js/catalog.js", "/js/ai-common.js", "/js/ai-mood.js" }.Select(s => html.IndexOf(s, StringComparison.Ordinal)).ToList();
        Assert.All(order, i => Assert.True(i > 0));
        Assert.Equal(order.OrderBy(i => i), order);                                   // catalog.js before ai-common.js before ai-mood.js

        var mood = await c.GetStringAsync("/js/ai-mood.js");
        Assert.Contains("/api/ai/mood", mood);
        Assert.Contains("MTC.requireLogin", mood);                                    // visitors get the existing login dialog
        Assert.Contains("mtc:cards", mood);                                           // the Add to watchlist buttons are synced after rendering
        Assert.Contains("hideSeen", mood);
        Assert.Contains("prefers-reduced-motion", mood);

        var common = await c.GetStringAsync("/js/ai-common.js");
        Assert.Contains("C.cardWith", common);                                        // the standard catalog card, with the watchlist button
        Assert.Contains("esc(r.explanation)", common);                                // AI text is always escaped
        Assert.Contains("Demo AI", common);

        // The shared card keeps its one-argument shape for the existing pages that call items.map(C.card).
        var catalog = await c.GetStringAsync("/js/catalog.js");
        Assert.Contains("C.card = (it) => C.cardWith(it, \"\");", catalog);
        Assert.Contains(".map(C.card)", await c.GetStringAsync("/js/browse.js"));
    }

    [Fact]
    public async Task No_secret_or_token_reaches_the_browser_on_this_page()
    {
        var c = _live.NewClient();
        foreach (var url in new[] { "/AIDiscovery", "/js/ai-mood.js", "/js/ai-common.js" })
        {
            var text = await c.GetStringAsync(url);
            Assert.DoesNotContain("test-token-not-real", text);
            Assert.DoesNotContain("ReadAccessToken", text);
            Assert.DoesNotContain("Bearer ", text);
        }
    }

    [Fact]
    public async Task Existing_pages_and_navigation_are_unaffected()
    {
        var c = _live.NewClient();
        foreach (var nav in new[] { "data-nav=\"home\"", "data-nav=\"browse\"", "data-nav=\"ai\"", "data-nav=\"watchlist\"" })
            Assert.Contains(nav, await c.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Browse")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/titles/browse?type=movie")).StatusCode);
    }
}
