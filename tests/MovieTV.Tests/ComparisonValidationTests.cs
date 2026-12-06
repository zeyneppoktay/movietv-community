using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

// ---------------------------------------------------------------------------------------------------------------------------
// Access, antiforgery and server-side validation (nothing here depends on the page's JavaScript)
// ---------------------------------------------------------------------------------------------------------------------------
public class ComparisonValidationApiTests : IClassFixture<CompareFactory>
{
    private readonly CompareFactory _f;
    public ComparisonValidationApiTests(CompareFactory f) => _f = f;
    private Task<HttpClient> Member() => Api.UserAsync(_f, AiApi.NewUser());

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Raw(HttpClient c, string json, bool token = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/compare") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (token) req.Headers.Add("RequestVerificationToken", await c.GetTokenAsync("/"));
        var res = await c.SendAsync(req);
        return (res.StatusCode, await AiApi.ReadJson(res));
    }

    private static string Body(string titles, string? question = null) => $$"""{ "titles": {{titles}}, "question": {{(question is null ? "null" : JsonSerializer.Serialize(question))}} }""";

    [Fact]
    public async Task Visitors_cannot_compare_and_the_page_itself_is_public()
    {
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Cmp.Post(anon, new[] { Cmp.T(3101), Cmp.T(3102) })).Status);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/AIDiscovery/Compare")).StatusCode);
    }

    [Fact]
    public async Task A_post_without_the_antiforgery_header_is_rejected_and_nothing_is_fetched()
    {
        var c = await Member();
        var before = _f.Handler.Requests.Count;
        var res = await c.PostAsJsonAsync("/api/ai/compare", new { titles = new[] { Cmp.T(3101), Cmp.T(3102) } });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(before, _f.Handler.Requests.Count);
    }

    [Theory]
    [InlineData("""[{"id":3101,"type":"movie"}]""", "Compare from 2 to 3 titles.")]                                                                    // one title
    [InlineData("""[{"id":3101,"type":"movie"},{"id":3102,"type":"movie"},{"id":3103,"type":"movie"},{"id":3104,"type":"movie"}]""", "Compare from 2 to 3 titles.")]   // four
    [InlineData("""[]""", "Compare from 2 to 3 titles.")]
    [InlineData("""[{"id":3101,"type":"movie"},{"id":3101,"type":"movie"}]""", "Each title can be compared only once.")]                              // the same title twice
    [InlineData("""[{"id":3101,"type":"movie"},{"id":0,"type":"movie"}]""", "Every title needs a TMDB id and a type of movie or tv.")]
    [InlineData("""[{"id":3101,"type":"movie"},{"id":-5,"type":"movie"}]""", "Every title needs a TMDB id and a type of movie or tv.")]
    [InlineData("""[{"id":3101,"type":"movie"},{"id":3102,"type":"book"}]""", "Every title needs a TMDB id and a type of movie or tv.")]
    [InlineData("""[{"id":3101,"type":"movie"},{"id":3102}]""", "Every title needs a TMDB id and a type of movie or tv.")]
    [InlineData("""[{"id":3101,"type":"movie"},null]""", "Every title needs a TMDB id and a type of movie or tv.")]
    [InlineData("""[{"id":3101,"type":"movie"},{"id":3201,"type":"tv"}]""", "Compare films with films, or TV series with TV series.")]        // a film and a series
    [InlineData("""[{"id":3101,"type":"movie"},{"id":3101,"type":"tv"}]""", "Compare films with films, or TV series with TV series.")]        // the same id, two types
    public async Task Invalid_selections_are_rejected_by_the_server_with_a_clear_message_before_any_tmdb_call(string titles, string message)
    {
        var c = await Member();
        var before = _f.Handler.Requests.Count;
        var (status, body) = await Raw(c, Body(titles));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(message, body.GetProperty("error").GetString());
        Assert.Equal(before, _f.Handler.Requests.Count);                                              // validated first: TMDB was never asked
    }

    [Theory]
    [InlineData("""[{"id":3101,"type":"movie"},{"id":99999,"type":"movie"}]""", "The film with TMDB id 99999 was not found in the catalog.")]
    [InlineData("""[{"id":3201,"type":"tv"},{"id":99999,"type":"tv"}]""", "The TV series with TMDB id 99999 was not found in the catalog.")]
    [InlineData("""[{"id":3101,"type":"movie"},{"id":3201,"type":"movie"}]""", "The film with TMDB id 3201 was not found in the catalog.")]   // 3201 is a series, not a film
    [InlineData("""[{"id":3201,"type":"tv"},{"id":3101,"type":"tv"}]""", "The TV series with TMDB id 3101 was not found in the catalog.")]
    public async Task Titles_that_do_not_exist_in_the_catalog_are_rejected_not_invented(string titles, string message)
    {
        var (status, body) = await Raw(await Member(), Body(titles));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(message, body.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "titles": null }""")]
    [InlineData("""{ "titles": "3101" }""")]
    [InlineData("{ not json")]
    [InlineData("")]
    public async Task Malformed_or_empty_bodies_are_a_clean_400_never_a_server_error(string json)
    {
        var (status, body) = await Raw(await Member(), json);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.DoesNotContain("Exception", body.ValueKind == JsonValueKind.Undefined ? "" : body.GetRawText());
    }

    [Fact]
    public async Task The_question_is_limited_to_300_characters_and_a_blank_one_is_ignored()
    {
        var c = await Member();
        var titles = new[] { Cmp.T(3101), Cmp.T(3102) };
        var (tooLong, error) = await Cmp.Post(c, titles, new string('x', 301));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong);
        Assert.Equal("Your question can be at most 300 characters.", error.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Cmp.Post(c, titles, new string('x', 300))).Status);                 // exactly 300 is fine
        Assert.Equal(HttpStatusCode.OK, (await Cmp.Post(c, titles, "   ")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Cmp.Post(c, titles, null)).Status);
    }

    [Fact]
    public async Task A_question_containing_markup_is_treated_as_plain_text_and_is_returned_escaped_by_json_only()
    {
        var (status, body) = await Cmp.Post(await Member(), new[] { Cmp.T(3101), Cmp.T(3102) }, "<script>alert(1)</script> which is longer?");
        Assert.Equal(HttpStatusCode.OK, status);
        var analysis = body.GetProperty("analysis");
        Assert.Equal("<script>alert(1)</script> which is longer?", analysis.GetProperty("question").GetString());   // data, for the page to escape
        Assert.DoesNotContain("<script>", analysis.GetProperty("answer").GetString());                                // the AI text never repeats it
    }

    [Fact]
    public async Task The_response_never_carries_a_user_id_or_anything_about_the_member()
    {
        var name = AiApi.NewUser();
        var c = await Api.UserAsync(_f, name);
        var raw = (await Cmp.Ok(c, new[] { Cmp.T(3101), Cmp.T(3102) })).GetRawText();
        Assert.DoesNotContain(name, raw);
        Assert.DoesNotContain("userId", raw, StringComparison.OrdinalIgnoreCase);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// A faulty provider cannot change what the member sees
// ---------------------------------------------------------------------------------------------------------------------------
public class ComparisonProviderFailureTests : IClassFixture<CompareFaultyFactory>
{
    private readonly CompareFaultyFactory _f;
    public ComparisonProviderFailureTests(CompareFaultyFactory f) => _f = f;

    private static readonly AiProviderInfo Info = new("Liar", false, "Genuine AI");
    private static ComparisonResponse Resp(string? summary, IReadOnlyList<ComparisonInsight>? insights = null, string? answer = null, string? notice = null) =>
        new(Info, Array.Empty<ComparisonColumn>(), Array.Empty<ComparisonRow>(), Array.Empty<string>(), summary!, insights, answer, notice);

    private async Task<(HttpStatusCode Status, JsonElement Body)> Ask(string? question = null) =>
        await Cmp.Post(await Api.UserAsync(_f, AiApi.NewUser()), new[] { Cmp.T(3101), Cmp.T(3102) }, question);

    [Fact]
    public async Task A_null_or_malformed_provider_answer_is_a_clean_502_with_a_friendly_message()
    {
        _f.Provider.Compare = _ => null;
        var (status, body) = await Ask();
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal("The AI service returned an answer we could not use. Please try again.", body.GetProperty("error").GetString());

        _f.Provider.Compare = _ => Resp("   ");
        Assert.Equal(HttpStatusCode.BadGateway, (await Ask()).Status);
        _f.Provider.Compare = _ => Resp(null);
        Assert.Equal(HttpStatusCode.BadGateway, (await Ask()).Status);
    }

    [Fact]
    public async Task Structurally_broken_insights_are_dropped_or_sanitised_never_a_server_error()
    {
        // null rows/columns/shared lists from the provider are ignored (the server rebuilds them); null insight list is fine
        _f.Provider.Compare = _ => new ComparisonResponse(Info, null!, null!, null!, "Alpha Film and Beta Film are both films.", null, null, null);
        var (s0, b0) = await Ask();
        Assert.Equal(HttpStatusCode.OK, s0);
        Assert.Equal(0, b0.GetProperty("analysis").GetProperty("insights").GetArrayLength());

        // null element, null text/kind/basis, empty basis, unknown fact key, empty text, unknown kind: only the one valid insight survives
        _f.Provider.Compare = _ => Resp("Alpha Film and Beta Film are both films.", new ComparisonInsight[]
        {
            new ComparisonInsight("difference", "Alpha Film runs 148 min; Beta Film runs 169 min.", new[] { "length" }),   // valid first, so later null fields reach the duplicate check
            null!,
            new ComparisonInsight("difference", null!, new[] { "length" }),
            new ComparisonInsight(null!, "Alpha Film runs 148 min; Beta Film runs 169 min.", new[] { "length" }),
            new ComparisonInsight("difference", "Alpha Film runs 148 min; Beta Film runs 169 min.", null!),
            new ComparisonInsight("difference", "Alpha Film runs 148 min; Beta Film runs 169 min.", new string[0]),
            new ComparisonInsight("difference", "Alpha Film runs 148 min; Beta Film runs 169 min.", new[] { "no_such_fact", "" }),
            new ComparisonInsight("difference", "", new[] { "length" }),
            new ComparisonInsight("opinion", "Alpha Film runs 148 min; Beta Film runs 169 min.", new[] { "length" }),
            new ComparisonInsight("difference", "Alpha Film runs 148 min; Beta Film runs 169 min.", new[] { "length" }),
        }, answer: "   ", notice: "   ");
        var (status, body) = await Ask();
        Assert.Equal(HttpStatusCode.OK, status);
        var analysis = body.GetProperty("analysis");
        var texts = analysis.GetProperty("insights").EnumerateArray().Select(i => i.GetProperty("text").GetString()).ToList();
        Assert.Single(texts);
        Assert.Equal("Alpha Film runs 148 min; Beta Film runs 169 min.", texts[0]);
        Assert.Contains("could not be checked", analysis.GetProperty("notice").GetString());

        // an over-long summary is replaced by the server's neutral summary
        _f.Provider.Compare = _ => Resp(new string('a', 5000));
        var (s2, b2) = await Ask();
        Assert.Equal(HttpStatusCode.OK, s2);
        Assert.StartsWith("Compared 2 films", b2.GetProperty("analysis").GetProperty("summary").GetString());
    }

    [Fact]
    public async Task A_provider_outage_is_a_clean_503_and_an_unexpected_crash_leaks_nothing()
    {
        _f.Provider.Compare = _ => throw new AiProviderUnavailableException("secret upstream detail");
        var (status, body) = await Ask();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("The AI service is temporarily unavailable. Please try again in a moment.", body.GetProperty("error").GetString());
        Assert.DoesNotContain("secret", body.GetRawText());

        _f.Provider.Compare = _ => throw new InvalidOperationException("kaboom internal detail");
        var res = await Api.SendAsync(await Api.UserAsync(_f, AiApi.NewUser()), HttpMethod.Post, "/api/ai/compare", new { titles = new[] { Cmp.T(3101), Cmp.T(3102) } });
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.DoesNotContain("kaboom", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Hallucinated_facts_unsupported_claims_and_verdicts_never_reach_the_member()
    {
        ComparisonRequest? seen = null;
        _f.Provider.Compare = req =>
        {
            seen = req;
            return new ComparisonResponse(Info,
                new[] { new ComparisonColumn(1, MediaType.Tv, "Invented Title") },
                new[] { new ComparisonRow("TMDB score", new[] { "10/10", "10/10" }, "tmdb_score"), new ComparisonRow("Invented", new[] { "x", "y" }, "invented") },
                new[] { "Western" },
                "Alpha Film won three Oscars and critics call it a masterpiece.",
                new[]
                {
                    new ComparisonInsight("difference", "Alpha Film runs 148 min; Beta Film runs 169 min.", new[] { "length" }),          // true
                    new ComparisonInsight("difference", "Alpha Film runs 200 minutes.", new[] { "length" }),                              // invented number
                    new ComparisonInsight("difference", "Beta Film is better than Alpha Film.", new[] { "tmdb_score" }),                  // verdict
                    new ComparisonInsight("similarity", "Both were directed by someone famous.", new[] { "awards" }),                     // no such fact row
                    new ComparisonInsight("difference", "Both screened at Cannes.", new[] { "release" }),                                 // a place the facts do not contain: no number, no banned word
                },
                "Critics say Beta Film is better.", "Beta Film won an Emmy.");
        };
        var (status, body) = await Ask("Which is better?");
        Assert.Equal(HttpStatusCode.OK, status);

        // the facts are the server's, whatever the provider put in them
        Assert.Equal("Alpha Film | Beta Film", string.Join(" | ", body.GetProperty("titles").EnumerateArray().Select(t => t.GetProperty("title").GetString())));
        Assert.Equal("148 min | 169 min", Cmp.Values(Cmp.Row(body, "length")));
        Assert.Equal("8.4/10 (5,000 votes) | 8.6/10 (7,000 votes)", Cmp.Values(Cmp.Row(body, "tmdb_score")));
        Assert.False(Cmp.HasRow(body, "invented"));
        Assert.DoesNotContain("Western", body.GetRawText());
        Assert.DoesNotContain("Invented Title", body.GetRawText());
        Assert.Equal("Faulty", body.GetProperty("provider").GetProperty("name").GetString());        // identity is the registered provider's

        // the text: the summary was replaced, the answer and notice dropped, and only the supported insights survive
        var analysis = body.GetProperty("analysis");
        Assert.StartsWith("Compared 2 films: Alpha Film, Beta Film.", analysis.GetProperty("summary").GetString());
        Assert.DoesNotContain("Oscar", body.GetRawText());
        Assert.Equal(JsonValueKind.Null, analysis.GetProperty("answer").ValueKind);
        var texts = analysis.GetProperty("insights").EnumerateArray().Select(i => i.GetProperty("text").GetString()).ToList();
        Assert.Contains("Alpha Film runs 148 min; Beta Film runs 169 min.", texts);
        Assert.DoesNotContain(texts, t => t!.Contains("200") || t.Contains("better") || t.Contains("famous") || t.Contains("Cannes"));   // including a claim with no number and no banned word
        Assert.Contains("could not be checked", analysis.GetProperty("notice").GetString());
        Assert.DoesNotContain("Emmy", analysis.GetProperty("notice").GetString());

        // what the provider was given: catalog records, community ratings from the database, the question; no member data
        Assert.NotNull(seen);
        Assert.Equal(new[] { 3101, 3102 }, seen!.Titles.Select(t => t.TmdbId));
        Assert.Equal(2, seen.Community!.Count);
        Assert.Equal("Which is better?", seen.CleanQuestion);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// The TMDB fields the comparison uses, and what happens when TMDB leaves them out
// ---------------------------------------------------------------------------------------------------------------------------
public class ComparisonTmdbMappingTests
{
    private sealed class JsonClient : ITmdbClient
    {
        private readonly string _json;
        public JsonClient(string json) => _json = json;
        public Task<JsonElement?> GetAsync(string path, IReadOnlyDictionary<string, string?> query, TimeSpan ttl, CancellationToken ct = default) =>
            Task.FromResult<JsonElement?>(JsonDocument.Parse(_json).RootElement.Clone());
    }

    private static Task<TitleDetails> Map(string json, MediaType type) =>
        new TmdbCatalog(new JsonClient(json), Options.Create(new TmdbOptions { ReadAccessToken = "t" })).GetDetailsAsync(type, 1, CancellationToken.None)!;

    private static readonly string Film = """
    { "id": 1, "title": "F", "release_date": "2010-05-01", "runtime": 148, "vote_average": 8.4, "vote_count": 100, "budget": 160000000, "revenue": 2923706026,
      "production_companies": [ {"name":"A"}, {"name":"B"}, {"name":"A"}, {"name":"C"}, {"name":"D"}, {"name":"E"}, {"name":"F"}, {"name":" "} ],
      "networks": [ {"name":"Should Not Appear"} ], "genres": [ {"id":18,"name":"Drama"} ],
      "credits": { "cast": [], "crew": [ {"job":"Director","name":"Dana"}, {"job":"Director","name":"Eli"}, {"job":"Editor","name":"Fay"}, {"job":"Director","name":"Dana"} ] } }
    """;

    [Fact]
    public async Task A_film_exposes_companies_directors_budget_and_revenue_from_the_details_response()
    {
        var d = await Map(Film, MediaType.Movie);
        Assert.Equal(new[] { "A", "B", "C", "D", "E" }, d.ProductionCompanies);                 // distinct, blank skipped, at most five
        Assert.Equal(new[] { "Dana", "Eli" }, d.Directors);
        Assert.Equal("Directed by Dana, Eli", d.CreditLine);
        Assert.Equal(160_000_000L, d.Budget);
        Assert.Equal(2_923_706_026L, d.Revenue);                                                // larger than an int
        Assert.Empty(d.Networks);                                                               // films have no networks
        Assert.Empty(d.Creators);
    }

    [Fact]
    public async Task A_series_exposes_networks_creators_and_episode_length_and_ignores_film_money()
    {
        var d = await Map("""
        { "id": 1, "name": "S", "first_air_date": "2015-09-01", "number_of_seasons": 5, "number_of_episodes": 62, "episode_run_time": [45, 50],
          "budget": 99, "revenue": 99, "networks": [ {"name":"Net A"}, {"name":"Net B"} ], "production_companies": [ {"name":"Studio"} ],
          "created_by": [ {"name":"Cora"} ], "genres": [], "credits": { "cast": [], "crew": [] } }
        """, MediaType.Tv);
        Assert.Equal(new[] { "Net A", "Net B" }, d.Networks);
        Assert.Equal(new[] { "Cora" }, d.Creators);
        Assert.Equal(new[] { "Studio" }, d.ProductionCompanies);
        Assert.Equal(45, d.RuntimeMinutes);                                                     // the first listed episode length
        Assert.Equal((5, 62), (d.Seasons, d.Episodes));
        Assert.Null(d.Budget); Assert.Null(d.Revenue);
        Assert.Empty(d.Directors);
    }

    [Fact]
    public async Task Zero_unknown_and_absent_values_become_null_or_empty_never_zero()
    {
        var zeros = await Map("""{ "id": 1, "title": "Z", "runtime": 0, "budget": 0, "revenue": 0, "vote_average": 0, "vote_count": 0 }""", MediaType.Movie);
        Assert.Null(zeros.Budget); Assert.Null(zeros.Revenue); Assert.Null(zeros.RuntimeMinutes); Assert.Null(zeros.VoteAverage);
        Assert.Empty(zeros.ProductionCompanies); Assert.Empty(zeros.Directors); Assert.Empty(zeros.Cast);

        var bare = await Map("""{ "id": 1, "title": "Bare" }""", MediaType.Movie);                  // nothing but an id and a title
        Assert.Null(bare.Budget); Assert.Null(bare.Revenue); Assert.Null(bare.Seasons); Assert.Null(bare.Status);
        Assert.Empty(bare.ProductionCompanies); Assert.Empty(bare.Networks); Assert.Empty(bare.Creators);

        var odd = await Map("""{ "id": 1, "name": "Odd", "production_companies": "none", "networks": null, "created_by": {}, "budget": "lots" }""", MediaType.Tv);
        Assert.Empty(odd.ProductionCompanies); Assert.Empty(odd.Networks); Assert.Empty(odd.Creators); Assert.Null(odd.Budget);   // wrong shapes are ignored, not crashed on
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// The page
// ---------------------------------------------------------------------------------------------------------------------------
public class ComparisonPageTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public ComparisonPageTests(AppFactory f) => _f = f;

    [Fact]
    public async Task The_compare_page_is_public_labelled_as_demo_and_every_control_has_a_label()
    {
        var html = await _f.NewClient().GetStringAsync("/AIDiscovery/Compare");
        Assert.Contains("Demo AI", html);
        Assert.Contains("not a language model", html);
        Assert.Contains("You will be asked to log in first", html);
        Assert.Contains("ai-compare.js", html);
        Assert.Contains("compared with films and series with series", html, StringComparison.OrdinalIgnoreCase);
        var nav = Regex.Match(html, "<nav class=\"subnav ai-nav\".*?</nav>", RegexOptions.Singleline).Value;
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/Compare\")(?=[^>]*aria-current=\"page\")[^>]*>Compare</a>", nav);
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery\")(?![^>]*aria-current)[^>]*>Mood</a>", nav);
        foreach (var id in new[] { "cmp-q", "cmp-question" }) Assert.Contains($"for=\"{id}\"", html);      // each field has a visible label
        Assert.Contains("aria-live=\"polite\"", html);
        Assert.Contains("id=\"cmp-error\" role=\"alert\"", html);
        Assert.Contains("id=\"cmp-hits-error\" role=\"alert\"", html);
    }

    [Fact]
    public async Task Members_do_not_see_the_login_hint_and_the_sample_notice_appears_only_in_sample_mode()
    {
        var member = await Api.UserAsync(_f, AiApi.NewUser());
        Assert.DoesNotContain("You will be asked to log in first", await member.GetStringAsync("/AIDiscovery/Compare"));
        Assert.Contains("only the 11 sample titles can be searched and compared", await _f.NewClient().GetStringAsync("/AIDiscovery/Compare"));   // this factory has no TMDB token
    }

    [Fact]
    public async Task The_other_tabs_still_work_and_link_to_compare()
    {
        var client = _f.NewClient();
        foreach (var url in new[] { "/AIDiscovery", "/AIDiscovery/ForYou" })
        {
            var html = await client.GetStringAsync(url);
            Assert.Matches("<a[^>]*href=\"/AIDiscovery/Compare\"[^>]*>Compare</a>", html);
        }
    }
}
