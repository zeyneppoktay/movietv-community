using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>
/// The four AI pages must never be left on a loading skeleton: every response is checked and drawn through the shared guard, the request's
/// cleanup runs in a finally block, and the long-wait note is tied to the request. These checks read the scripts exactly as the server
/// serves them. (Behaviour is also exercised in a browser; this keeps the structure from being undone by a later edit.)
/// </summary>
public class AiPageDefensiveScriptTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AiPageDefensiveScriptTests(AppFactory f) => _f = f;

    private Task<string> Js(string name) => _f.NewClient().GetStringAsync("/js/" + name);

    public static IEnumerable<object[]> Pages() => new[]
    {
        new object[] { "ai-mood.js", "AI.shape.mood", "/api/ai/mood" },
        new object[] { "ai-foryou.js", "AI.shape.personalized", "/api/ai/personalized" },
        new object[] { "ai-compare.js", "AI.shape.compare", "/api/ai/compare" },
        new object[] { "ai-chat.js", "AI.shape.chat", "/api/ai/chat" },
    };

    [Theory, MemberData(nameof(Pages))]
    public async Task Each_page_checks_and_draws_the_answer_through_the_shared_guard_and_cleans_up_in_a_finally_block(string script, string shape, string endpoint)
    {
        var js = await Js(script);
        Assert.Contains("AI.present(", js);                                   // the answer is validated and drawn under try/catch
        Assert.Contains(shape, js);                                           // with this page's own shape check
        Assert.Contains("AI.waitNote(", js);                                  // the 20 s note belongs to the request ...
        Assert.Matches(new Regex(@"finally\s*\{[^}]*wait\.stop\(\)"), js);    // ... and is stopped in the finally block, whatever happened
        Assert.Contains("timeout: 150000", js);                               // the request's own timeout is unchanged
        // the request is awaited inside try, so an unexpected exception can never skip the cleanup
        Assert.Matches(new Regex(@"try\s*\{\s*res\s*=\s*await\s*MTC\.api\(""" + Regex.Escape(endpoint)), js);
        // no page draws a successful answer directly any more
        Assert.DoesNotMatch(new Regex(@"if \(res\.ok\) \{ render\("), js);
    }

    [Fact]
    public async Task The_shared_helpers_define_the_shape_checks_the_guard_and_the_20_second_note_with_the_agreed_wording()
    {
        var js = await Js("ai-common.js");
        foreach (var f in new[] { "mood(d)", "personalized(d)", "compare(d)", "chat(d)" }) Assert.Contains(f, js);
        Assert.Contains("AI.present = ", js);
        Assert.Contains("console.error(", js);                                // the real problem / exception is logged, not swallowed
        Assert.Contains("AI.LONG_WAIT_MS = 20000", js);
        Assert.Contains("Still working: your AI provider is generating your answer...", js);   // the neutral wording; see AiProgressTests
    }

    [Fact]
    public async Task The_two_pages_with_a_special_400_branch_also_end_their_loading_state_there()
    {
        var mood = await Js("ai-mood.js");
        Assert.Matches(new Regex(@"res\.status === 400\) \{[^}]*aria-busy"", ""false""\)"), mood);
        var compare = await Js("ai-compare.js");
        Assert.Matches(new Regex(@"res\.status === 400\) \{ state\(""error""\)"), compare);
    }

    [Fact]
    public void The_local_model_timeout_is_still_120_seconds()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "MovieTV.Web", "appsettings.Development.json"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var json = File.ReadAllText(Path.Combine(dir!.FullName, "src", "MovieTV.Web", "appsettings.Development.json"));
        Assert.Matches(new Regex(@"""ollama-local""\s*:\s*\{[^}]*""TimeoutSeconds""\s*:\s*120"), json);   // not reduced to 45
    }
}
