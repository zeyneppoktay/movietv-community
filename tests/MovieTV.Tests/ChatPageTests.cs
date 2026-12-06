using System.Net;
using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>The AI Chat page shell: public, original prototype look, an enabled and current Chat tab, accessible structure and the script contracts.</summary>
public class ChatPageTests : IClassFixture<TmdbConfiguredFactory>, IClassFixture<AppFactory>
{
    private readonly TmdbConfiguredFactory _live;
    private readonly AppFactory _noToken;
    public ChatPageTests(TmdbConfiguredFactory live, AppFactory noToken) { _live = live; _noToken = noToken; }

    private static int Count(string html, string pattern) => Regex.Matches(html, pattern).Count;

    [Fact]
    public async Task The_page_is_public_with_an_accessible_conversation_structure()
    {
        var res = await _live.NewClient().GetAsync("/AIDiscovery/Chat");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                              // visitors can read it; the API enforces login
        var html = await res.Content.ReadAsStringAsync();

        Assert.Contains("class=\"hero aic-hero\"", html);
        Assert.Matches(@"<title>Chat\s*(·|&#xB7;|&#183;)\s*AI Discovery", html);
        Assert.Contains("id=\"aic-log\" role=\"log\" aria-live=\"polite\"", html);   // the conversation is a polite live log
        Assert.Contains("aria-label=\"Conversation with the AI assistant\"", html);
        Assert.Contains("<label for=\"aic-input\" class=\"sr-only\">Your message</label>", html);   // labelled input
        Assert.Contains("id=\"aic-input\" maxlength=\"1000\"", html);                  // the server limit
        Assert.Contains("id=\"aic-input-error\" class=\"err\" role=\"alert\"", html);  // validation message
        Assert.Contains("id=\"aic-typing\" role=\"status\" hidden", html);             // the typing indicator, hidden until a request is running
        Assert.Contains("id=\"aic-error\" role=\"alert\" hidden", html);               // error state with a retry
        Assert.Contains("id=\"aic-retry\"", html);
        Assert.Contains("id=\"aic-clear\" hidden", html);                              // "Clear conversation" appears once there is a conversation
        Assert.Contains("Clear conversation", html);
        Assert.Equal(4, Count(html, "class=\"chip\" data-text=\""));                     // example questions
        Assert.Equal(1, Count(html, "<h1"));
    }

    [Fact]
    public async Task The_top_note_says_plainly_that_this_is_a_demo_and_not_a_language_model()
    {
        var html = await _live.NewClient().GetStringAsync("/AIDiscovery/Chat");
        var note = Regex.Match(html, "<p class=\"note sim\">.*?</p>", RegexOptions.Singleline).Value;

        Assert.Contains("<b>Demo AI (rule-based mock, no language model).</b>", note);
        Assert.Contains("rule-based, not a language model", note);
        Assert.Contains("does not understand full sentences", note);
        Assert.Contains("does not remember earlier messages", note);
        Assert.Contains("Titles, posters and ratings come from TMDB", note);
    }

    [Fact]
    public async Task The_chat_tab_is_an_enabled_link_and_current_and_the_other_tabs_link_to_their_pages()
    {
        var html = await _live.NewClient().GetStringAsync("/AIDiscovery/Chat");
        var tabs = Regex.Match(html, "<nav class=\"subnav ai-nav\".*?</nav>", RegexOptions.Singleline).Value;

        Assert.Equal(4, Count(tabs, "<a "));
        Assert.Equal(0, Count(tabs, "tab-soon"));
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/Chat\")(?=[^>]*aria-current=\"page\")[^>]*>Chat</a>", tabs);
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery\")(?![^>]*aria-current)[^>]*>Mood</a>", tabs);
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/ForYou\")(?![^>]*aria-current)[^>]*>For you</a>", tabs);
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/Compare\")(?![^>]*aria-current)[^>]*>Compare</a>", tabs);
        Assert.Matches("<a[^>]*data-nav=\"ai\"[^>]*aria-current=\"page\"", html);          // the header link is current too

        // and from the other pages the Chat tab is a plain link, not current
        foreach (var path in new[] { "/AIDiscovery", "/AIDiscovery/ForYou", "/AIDiscovery/Compare" })
        {
            var other = Regex.Match(await _live.NewClient().GetStringAsync(path), "<nav class=\"subnav ai-nav\".*?</nav>", RegexOptions.Singleline).Value;
            Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/Chat\")(?![^>]*aria-current)[^>]*>Chat</a>", other);
        }
    }

    [Fact]
    public async Task Scripts_load_in_order_and_the_page_has_no_secret_or_token()
    {
        var html = await _live.NewClient().GetStringAsync("/AIDiscovery/Chat");
        var order = new[] { "/js/catalog.js", "/js/ai-common.js", "/js/ai-chat.js" }.Select(s => html.IndexOf(s, StringComparison.Ordinal)).ToList();
        Assert.All(order, i => Assert.True(i > 0));
        Assert.Equal(order.OrderBy(i => i), order);                                     // catalog, then the shared AI helpers, then the chat

        Assert.DoesNotContain("test-token-not-real", html);                             // the configured TMDB token never reaches the browser
        Assert.DoesNotContain("Bearer", html);
        var js = await _live.NewClient().GetStringAsync("/js/ai-chat.js");
        Assert.DoesNotContain("test-token-not-real", js);
        Assert.DoesNotContain("api_key", js, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_script_keeps_the_conversation_only_in_session_storage_and_calls_only_the_chat_endpoint()
    {
        var js = await _live.NewClient().GetStringAsync("/js/ai-chat.js");
        Assert.Contains("sessionStorage", js);
        Assert.DoesNotContain("localStorage", js);                                      // gone when the tab closes
        Assert.Contains("MTC.api(\"/api/ai/chat\"", js);                                // the shared fetch wrapper adds the antiforgery header
        Assert.Contains("MTC.requireLogin(", js);                                       // visitors get the login dialog instead of a request
        Assert.Contains("AI.providerLine", js);                                         // every answer is labelled with its provider
        Assert.Contains("AI.resultCard", js);                                           // suggestions are the shared catalog cards
        Assert.DoesNotContain("api/watchlist", js);                                     // only the user's own button click (watchlist.js) may save a title
    }

    [Fact]
    public async Task Visitors_are_told_they_will_be_asked_to_log_in_and_members_are_not()
    {
        Assert.Contains("You will be asked to log in first", await _live.NewClient().GetStringAsync("/AIDiscovery/Chat"));

        var member = await Api.UserAsync(_live, AiApi.NewUser());
        var html = await member.GetStringAsync("/AIDiscovery/Chat");
        Assert.DoesNotContain("You will be asked to log in", html);
        Assert.Matches("id=\"aic\" data-user=\"[^\"]+\"", html);                       // the browser keys its conversation by member
    }

    [Fact]
    public async Task The_sample_notice_appears_only_in_sample_mode()
    {
        var sample = await _noToken.NewClient().GetStringAsync("/AIDiscovery/Chat");
        Assert.Contains("source-note is-sample", sample);
        Assert.Contains("only 11 sample titles", sample);

        var live = await _live.NewClient().GetStringAsync("/AIDiscovery/Chat");
        Assert.DoesNotContain("source-note is-sample", live);
    }

    [Fact]
    public async Task The_chat_styles_are_one_delimited_block_at_the_end_of_app_css()
    {
        var css = (await _live.NewClient().GetStringAsync("/css/app.css")).Replace("\r\n", "\n");
        var at = css.IndexOf("/* ==== AI Chat ==== */", StringComparison.Ordinal);
        Assert.True(at > 0);
        Assert.Equal(at, css.LastIndexOf("/* ==== AI Chat ==== */", StringComparison.Ordinal));   // one block only
        Assert.Contains(".aic-log {", css[at..]);
    }
}
