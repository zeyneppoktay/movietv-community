using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

/// <summary>
/// The six original FICTIONAL CHARACTERS in the sample community. They are plain sample seed data: flagged IsSample, no password,
/// locked out, labelled "Fictional Character" and "Sample" everywhere they appear, and based on no real person.
/// </summary>
public class FictionalCharacterTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public FictionalCharacterTests(AppFactory f) { _f = f; _ = f.Services; }   // start the host so migrations and seeding have run

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    private static readonly string[] UserNames =
        { "kettle_and_whiskers", "fanfare_fan", "biggest_and_best", "crossword_and_calm", "curtain_call_club", "allotment_and_ensembles" };

    private static readonly string[] Characters =
        { "Bramwell Pickering", "Ottoline Brasswick", "Wendell Fairbanks", "Ignatius Flint", "Perpetua Quillfeather", "Rosalind Ashcombe" };

    /// <summary>Real public figures' names (and the plain-language ways to refer to them or to politics) must never appear.</summary>
    // CultureInvariant matters: under a Turkish culture (tr-TR) plain IgnoreCase does not treat "I" and "i" as the same letter,
    // so a first-person "I ..." or a forbidden name containing an "i" would slip straight past a case-insensitive check.
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex RealWorld = new(
        @"\b(erdo[gğ]an|tayyip|recep|kim|jong|trump|donald|putin|vladimir|vlad|macron|emmanuel|jinping|xi|biden|obama|merkel|zelensky|" +
        @"president|prime minister|minister|leader|dictator|regime|kremlin|elys[ée]e|white house|election|parliament|government|politic\w*|party)\b", Loose);

    private static readonly Regex FirstPerson = new(@"\b(i|i'm|i'd|i've|i'll|me|my|mine|myself|we|our|ours|us)\b", Loose);

    // ---- the profiles ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_six_characters_exist_each_with_their_own_username_name_and_fictional_bio()
    {
        await using var db = NewDb();
        var users = await db.Users.Where(u => UserNames.Contains(u.UserName!)).ToListAsync();
        Assert.Equal(6, users.Count);
        for (var i = 0; i < 6; i++)
        {
            var u = users.Single(x => x.UserName == UserNames[i]);
            Assert.Equal($"{Characters[i]} (Fictional Character)", u.DisplayName);              // the made-up name AND the label
            Assert.StartsWith("FICTIONAL CHARACTER, not based on any real person.", u.Bio);
            Assert.True(u.Bio!.Length is > 100 and <= 300);                                       // a short bio of their own (the column allows 300)
        }
        Assert.Equal(6, users.Select(u => u.Bio).Distinct().Count());                          // each bio describes a different taste
        Assert.Equal(6, users.Select(u => u.DisplayName).Distinct().Count());
    }

    [Fact]
    public async Task No_real_public_figures_name_or_identity_appears_anywhere_in_the_sample_community()
    {
        await using var db = NewDb();
        var text = new List<string>();
        foreach (var u in await db.Users.Where(u => u.IsSample).ToListAsync()) text.AddRange(new[] { u.UserName!, u.DisplayName, u.Bio ?? "", u.Email ?? "" });
        foreach (var r in await db.Reviews.Where(r => r.IsSample).ToListAsync()) text.AddRange(new[] { r.Title, r.Body });
        text.AddRange(FictionalCharacterData.Members.SelectMany(m => new[] { m.UserName, m.DisplayName, m.Bio }));
        text.AddRange(FictionalCharacterData.Entries.SelectMany(e => new[] { e.UserName, e.Title, e.Review ?? "" }));
        Assert.All(text, s => Assert.False(RealWorld.IsMatch(s), $"real-world reference in: {s}"));

        // ...and nothing the visitor can see on the title pages or in the community API mentions one either
        foreach (var (type, id) in new[] { ("movie", 27205), ("movie", 157336), ("movie", 496243), ("movie", 278), ("movie", 129), ("movie", 150540), ("tv", 1396), ("tv", 97546) })
        {
            var json = (await Community.Get(_f.NewClient(), type, id)).GetRawText();
            Assert.False(RealWorld.IsMatch(json), $"{type}/{id} API: {RealWorld.Match(json).Value}");
            var page = await _f.NewClient().GetStringAsync($"/title/{type}/{id}");
            Assert.False(Regex.IsMatch(page, @"erdo[gğ]an|tayyip|trump|putin|macron|jinping|jong-un|vladimir|donald", Loose), $"{type}/{id} page");
        }
    }

    [Fact]
    public async Task They_are_sample_seed_data_only_with_no_real_login_account()
    {
        await using var db = NewDb();
        var users = await db.Users.Where(u => UserNames.Contains(u.UserName!)).ToListAsync();
        Assert.All(users, u =>
        {
            Assert.True(u.IsSample);
            Assert.Null(u.PasswordHash);                                                        // no password: nothing to sign in with
            Assert.Equal(DateTimeOffset.MaxValue, u.LockoutEnd);                                // and locked out for ever
            Assert.EndsWith("@sample.invalid", u.Email);                                        // an address that can never receive mail
        });
        var ids = users.Select(u => u.Id).ToList();
        Assert.Empty(await db.UserRoles.Where(r => ids.Contains(r.UserId)).ToListAsync());      // not even the ordinary "User" role
        Assert.Empty(await db.UserLogins.Where(l => ids.Contains(l.UserId)).ToListAsync());     // no external logins
        Assert.Equal(0, await db.Users.CountAsync(u => !u.IsSample && UserNames.Contains(u.UserName!)));
    }

    [Theory]
    [InlineData("kettle_and_whiskers")]
    [InlineData("fanfare_fan")]
    [InlineData("biggest_and_best")]
    [InlineData("crossword_and_calm")]
    [InlineData("curtain_call_club")]
    [InlineData("allotment_and_ensembles")]
    public async Task Nobody_can_sign_in_as_a_fictional_character(string userName)
    {
        foreach (var password in new[] { "Passw0rdOK", "DemoUser2026", "DemoAdmin2026", userName })
        {
            var res = await _f.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = userName, ["Password"] = password });
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);                                    // the login form again, never a redirect
            Assert.Contains("Incorrect username or password", await res.Content.ReadAsStringAsync());
        }
        // The passwordless demo shortcut only knows the two demo accounts: asking it for a character signs in the demo user instead.
        var client = _f.NewClient();
        await client.PostFormAsync("/Account/DemoLogin", "/Account/Login", new() { ["role"] = userName });
        var profile = await client.GetStringAsync("/Profile");
        Assert.Contains("@mia_reels", profile);
        Assert.DoesNotContain("@" + userName, profile);
    }

    // ---- the reviews -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Each_character_has_three_to_five_reviews_labelled_Fictional_Character_in_an_impersonal_voice()
    {
        await using var db = NewDb();
        foreach (var name in UserNames)
        {
            var reviews = await db.Reviews.Where(r => r.User.UserName == name).ToListAsync();
            Assert.InRange(reviews.Count, 3, 5);
            Assert.All(reviews, r =>
            {
                Assert.True(r.IsSample);
                Assert.StartsWith("[Fictional Character] ", r.Body);                            // every single review carries the label itself
                Assert.InRange(r.Body.Length, 60, 1000);
                Assert.DoesNotContain("\"", r.Body); Assert.DoesNotContain("“", r.Body);        // never formatted as a direct quotation
                var body = r.Body["[Fictional Character] ".Length..];
                Assert.False(FirstPerson.IsMatch(body), $"first-person wording in: {body}");    // nothing reads as a statement by a person
                Assert.False(string.IsNullOrWhiteSpace(r.Title));
                Assert.False(r.IsRemoved);
            });
        }
        Assert.Equal(24, FictionalCharacterData.Entries.Count(e => e.Review is not null));
        Assert.All(FictionalCharacterData.Entries.Where(e => e.Review is not null), e => Assert.StartsWith(FictionalCharacterData.ReviewMarker, e.Review));
    }

    [Fact]
    public async Task Their_reviews_are_about_titles_that_exist_in_the_catalog_and_each_has_a_matching_rating()
    {
        var catalog = SampleCatalog.Keys.Select(k => (k.Type, k.Id)).ToHashSet();
        await using var db = NewDb();
        var ids = await db.Users.Where(u => UserNames.Contains(u.UserName!)).Select(u => u.Id).ToListAsync();
        var reviews = await db.Reviews.Where(r => ids.Contains(r.UserId)).ToListAsync();
        var ratings = await db.Ratings.Where(r => ids.Contains(r.UserId)).ToListAsync();
        Assert.Equal(24, reviews.Count); Assert.Equal(30, ratings.Count);
        Assert.All(reviews, r => Assert.Contains((r.MediaType, r.TmdbId), catalog));
        Assert.All(ratings, r => { Assert.Contains((r.MediaType, r.TmdbId), catalog); Assert.True(r.IsSample); Assert.InRange(r.Stars, 0.5, 5); });
        Assert.All(reviews, rv => Assert.Contains(ratings, r => r.UserId == rv.UserId && r.TmdbId == rv.TmdbId && r.MediaType == rv.MediaType));
        var names = SampleCatalog.Keys.ToDictionary(k => (k.Type, k.Id), k => k.Title);
        Assert.All(reviews, r => Assert.Equal(names[(r.MediaType, r.TmdbId)], r.Title));          // the stored title is the catalog title for that id
    }

    [Fact]
    public async Task Each_character_has_a_distinct_taste()
    {
        await using var db = NewDb();
        var taste = new Dictionary<string, HashSet<(MediaType, int)>>();
        foreach (var name in UserNames)
            taste[name] = (await db.Ratings.Where(r => r.User.UserName == name).Select(r => new { r.MediaType, r.TmdbId }).ToListAsync()).Select(r => (r.MediaType, r.TmdbId)).ToHashSet();
        foreach (var a in UserNames) foreach (var b in UserNames.Where(b => string.CompareOrdinal(a, b) < 0))
            Assert.False(taste[a].SetEquals(taste[b]), $"{a} and {b} rated exactly the same titles");
        var bodies = await db.Reviews.Where(r => UserNames.Contains(r.User.UserName!)).Select(r => r.Body).ToListAsync();
        Assert.Equal(bodies.Count, bodies.Distinct().Count());                                   // no copy-pasted jokes
    }

    // ---- where they show up ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Their_reviews_appear_in_the_community_section_labelled_Sample_and_Fictional_Character()
    {
        var d = await Community.Get(_f.NewClient(), "movie", 27205);                              // Inception
        var mine = d.GetProperty("reviews").EnumerateArray()
            .Where(r => UserNames.Contains(r.GetProperty("author").GetProperty("userName").GetString()!)).ToList();
        Assert.Equal(4, mine.Count);
        Assert.All(mine, r =>
        {
            Assert.True(r.GetProperty("author").GetProperty("isSample").GetBoolean());           // the UI shows its "Sample" tag
            Assert.EndsWith("(Fictional Character)", r.GetProperty("author").GetProperty("displayName").GetString());
            Assert.StartsWith("[Fictional Character] ", r.GetProperty("text").GetString());
            Assert.True(r.GetProperty("rating").GetDouble() is >= 0.5 and <= 5);                // each review shows its author's star rating
        });
        Assert.Contains(mine, r => r.GetProperty("author").GetProperty("userName").GetString() == "biggest_and_best");
    }

    [Fact]
    public async Task Every_title_with_sample_ratings_shows_them_separately_and_labelled_in_the_page_and_the_api()
    {
        await using var db = NewDb();
        foreach (var k in SampleCatalog.Keys)
        {
            var sampleRatings = await db.Ratings.CountAsync(r => r.TmdbId == k.Id && r.MediaType == k.Type && r.IsSample);
            if (sampleRatings == 0) continue;
            var realRatings = await db.Ratings.CountAsync(r => r.TmdbId == k.Id && r.MediaType == k.Type && !r.IsSample);
            var slug = k.Type == MediaType.Movie ? "movie" : "tv";
            var api = (await Community.Get(_f.NewClient(), slug, k.Id)).GetProperty("community");
            Assert.Equal(sampleRatings, api.GetProperty("sampleCount").GetInt32());              // the API reports how many are sample...
            Assert.Equal(realRatings, api.GetProperty("count").GetInt32());                      // ...apart from the real members' count
            Assert.NotEqual(JsonValueKind.Null, api.GetProperty("sampleAverage").ValueKind);

            var page = await _f.NewClient().GetStringAsync($"/title/{slug}/{k.Id}");
            Assert.Contains($"<span id=\"stat-sample-n\">{sampleRatings}</span>", page);
            Assert.Contains("from <span class=\"tag-sample\">Sample</span> members", page);
            Assert.Contains("are shown separately and are not counted above", page);             // the page says so in words
            Assert.DoesNotContain("id=\"stat-sample\" hidden", page);                            // ...and the line is visible (it is not hidden)
        }
    }

    [Fact]
    public async Task The_characters_count_as_labelled_sample_members_in_the_recommendation_engine()
    {
        using var f = new AppFactory();                                                          // its own database: this test deletes rows
        var c = await Api.UserAsync(f, "fan_of_space");
        foreach (var (id, stars) in new[] { (157336, 5.0), (150540, 4.5), (129, 5.0) })           // Interstellar, Inside Out, Spirited Away
            Assert.Equal(HttpStatusCode.Created, (await Community.Rate(c, "movie", id, stars)).StatusCode);

        string meId; List<string> characterIds;
        using (var scope = f.Services.CreateScope())
        {
            meId = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync("fan_of_space"))!.Id;
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            characterIds = await db.Users.Where(u => UserNames.Contains(u.UserName!)).Select(u => u.Id).ToListAsync();
        }
        var none = new HashSet<(int TmdbId, MediaType MediaType)>();

        CollaborativeResult withThem, withoutThem;
        using (var scope = f.Services.CreateScope())
            withThem = await new CollaborativeFilter(scope.ServiceProvider.GetRequiredService<AppDbContext>()).FindAsync(meId, none);
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Ratings.Where(r => characterIds.Contains(r.UserId)).ExecuteDeleteAsync();    // the same community without the six characters
            withoutThem = await new CollaborativeFilter(db).FindAsync(meId, none);
        }
        Assert.True(withThem.SampleNeighborCount >= withoutThem.SampleNeighborCount + 2,
            $"the characters should be similar sample members ({withThem.SampleNeighborCount} vs {withoutThem.SampleNeighborCount} without them)");

        // and the member sees them only as anonymous, labelled demo sample members in For You
        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/personalized", new { type = "" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("collaborative").GetProperty("sampleMembers").GetInt32() >= 1);
        var json = body.GetRawText();
        foreach (var name in UserNames.Concat(Characters)) Assert.DoesNotContain(name, json);   // never identified
    }

    // ---- seeding rules -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_original_nine_members_still_have_exactly_the_data_defined_for_them()
    {
        await using var db = NewDb();
        foreach (var m in SampleCommunityData.Members)
        {
            var u = await db.Users.SingleAsync(x => x.UserName == m.UserName);
            Assert.Equal(m.DisplayName, u.DisplayName); Assert.Equal(m.Bio, u.Bio); Assert.True(u.IsSample);
            var mine = SampleCommunityData.Entries.Where(e => e.UserName == m.UserName).ToList();
            var ratings = (await db.Ratings.Where(r => r.UserId == u.Id).ToListAsync()).Select(r => (r.MediaType, r.TmdbId, r.Stars)).OrderBy(x => x).ToList();
            Assert.Equal(mine.Select(e => (e.Type, e.TmdbId, e.Stars)).OrderBy(x => x).ToList(), ratings);
            var reviews = (await db.Reviews.Where(r => r.UserId == u.Id).ToListAsync()).Select(r => (r.MediaType, r.TmdbId, r.Title, r.Body)).OrderBy(x => x).ToList();
            Assert.Equal(mine.Where(e => e.Review is not null).Select(e => (e.Type, e.TmdbId, e.Title, e.Review!)).OrderBy(x => x).ToList(), reviews);
        }
    }

    [Fact]
    public async Task Seeding_again_is_idempotent_and_leaves_the_demo_users_and_the_original_members_untouched()
    {
        string Snapshot(AppDbContext db, IEnumerable<string> names)
        {
            var users = db.Users.AsNoTracking().Where(u => names.Contains(u.UserName!)).OrderBy(u => u.UserName).ToList();
            var ids = users.Select(u => u.Id).ToList();
            var rows = users.Select(u => $"u|{u.UserName}|{u.DisplayName}|{u.Bio}|{u.PasswordHash}|{u.IsSample}|{u.Email}")
                .Concat(db.Ratings.AsNoTracking().Where(r => ids.Contains(r.UserId)).OrderBy(r => r.UserId).ThenBy(r => r.TmdbId).ThenBy(r => r.MediaType)
                    .Select(r => $"r|{r.UserId}|{r.TmdbId}|{r.MediaType}|{r.Stars}|{r.UpdatedUtc:O}"))
                .Concat(db.Reviews.AsNoTracking().Where(r => ids.Contains(r.UserId)).OrderBy(r => r.UserId).ThenBy(r => r.TmdbId).ThenBy(r => r.MediaType)
                    .Select(r => $"v|{r.UserId}|{r.TmdbId}|{r.MediaType}|{r.Title}|{r.Body}|{r.CreatedUtc:O}"))
                .Concat(db.UserRoles.AsNoTracking().Where(r => ids.Contains(r.UserId)).OrderBy(r => r.UserId).Select(r => $"role|{r.UserId}|{r.RoleId}"));
            return string.Join("\n", rows);
        }
        var protectedNames = SampleCommunityData.Members.Select(m => m.UserName).Concat(new[] { "mia_reels", "reel_admin" }).ToList();

        await using var before = NewDb();
        var protectedBefore = Snapshot(before, protectedNames);
        var charactersBefore = Snapshot(before, UserNames);
        Assert.Contains("u|mia_reels|Mia Alvarez", protectedBefore);                              // the demo user is there...
        Assert.Contains("u|reel_admin|Alex Moreno", protectedBefore);                             // ...and so is the demo admin

        for (var i = 0; i < 2; i++)
            using (var scope = _f.Services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();      // the whole start-up seeding, twice more

        await using var after = NewDb();
        Assert.Equal(protectedBefore, Snapshot(after, protectedNames));                           // demo users + original members: byte-for-byte the same
        Assert.Equal(charactersBefore, Snapshot(after, UserNames));                               // nothing duplicated or rewritten
        Assert.Equal(6, await after.Users.CountAsync(u => UserNames.Contains(u.UserName!)));
        Assert.Equal(15, await after.Users.CountAsync(u => u.IsSample));
    }

    [Fact]
    public async Task An_existing_database_gains_the_characters_without_touching_what_it_already_has()
    {
        using var f = new AppFactory();                                                          // seeded: 9 original + 6 characters
        using (var scope = f.Services.CreateScope())
        {
            // simulate a database created BEFORE the characters existed (e.g. the developer's own): remove only them
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ids = await db.Users.Where(u => UserNames.Contains(u.UserName!)).Select(u => u.Id).ToListAsync();
            await db.Reviews.Where(r => ids.Contains(r.UserId)).ExecuteDeleteAsync();
            await db.Ratings.Where(r => ids.Contains(r.UserId)).ExecuteDeleteAsync();
            await db.Users.Where(u => ids.Contains(u.Id)).ExecuteDeleteAsync();
            Assert.Equal(9, await db.Users.CountAsync(u => u.IsSample));
        }
        string before;
        await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(f.ConnectionString).Options))
            before = string.Join("\n", (await db.Reviews.AsNoTracking().OrderBy(r => r.Id).ToListAsync()).Select(r => $"{r.Id}|{r.UserId}|{r.Body}|{r.CreatedUtc:O}"));

        using (var scope = f.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();          // the next start-up

        await using var after = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(f.ConnectionString).Options);
        Assert.Equal(15, await after.Users.CountAsync(u => u.IsSample));
        Assert.Equal(62, await after.Ratings.CountAsync()); Assert.Equal(44, await after.Reviews.CountAsync());
        var existingAfter = (await after.Reviews.AsNoTracking().OrderBy(r => r.Id).Take(20).ToListAsync()).Select(r => $"{r.Id}|{r.UserId}|{r.Body}|{r.CreatedUtc:O}");
        Assert.Equal(before, string.Join("\n", existingAfter));                                   // the original 20 reviews: same ids, text and dates
    }
}

/// <summary>Demo mode switched off (production-like): none of the sample data, the fictional characters included, is created.</summary>
public class FictionalCharactersAbsentWhenDemoOffTests : IClassFixture<DemoOffAppFactory>
{
    private readonly DemoOffAppFactory _f;
    public FictionalCharactersAbsentWhenDemoOffTests(DemoOffAppFactory f) { _f = f; _ = f.Services; }

    [Fact]
    public async Task No_fictional_characters_exist_when_demo_mode_is_off()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);
        Assert.Equal(0, await db.Users.CountAsync(u => u.IsSample));
        Assert.Equal(0, await db.Reviews.CountAsync());
        Assert.Equal(0, await db.Ratings.CountAsync());
    }
}

/// <summary>
/// Regression guard for the rule "fictional sample members' ratings never move the real community average": the average and the
/// member count come from REAL members only; sample ratings are reported (and labelled) separately; ordinary real-user rating behaviour
/// on titles without sample ratings is unchanged.
/// </summary>
public class CommunityAverageIgnoresSampleRatingsTests
{
    private static readonly (string Slug, int Id, string Name)[] SampleTitles =
    {
        ("movie", 27205, "Inception"), ("movie", 157336, "Interstellar"), ("movie", 496243, "Parasite"), ("movie", 278, "Shawshank"),
        ("movie", 129, "Spirited Away"), ("movie", 150540, "Inside Out"), ("tv", 1396, "Breaking Bad"), ("tv", 66732, "Stranger Things"),
        ("tv", 97546, "Ted Lasso"), ("tv", 87108, "Chernobyl"), ("tv", 42009, "Black Mirror"),
    };

    [Fact]
    public async Task One_real_rating_is_exactly_the_average_on_every_sample_title_whatever_the_sample_members_gave()
    {
        using var f = new AppFactory();
        var c = await Api.UserAsync(f, "solo_rater");
        foreach (var (slug, id, name) in SampleTitles)
        {
            var before = (await Community.Get(c, slug, id)).GetProperty("community");
            Assert.Equal(JsonValueKind.Null, before.GetProperty("average").ValueKind);             // sample ratings alone: no average at all
            Assert.Equal(0, before.GetProperty("count").GetInt32());

            Assert.Equal(HttpStatusCode.Created, (await Community.Rate(c, slug, id, 3)).StatusCode);
            var after = (await Community.Get(c, slug, id)).GetProperty("community");
            Assert.True(after.GetProperty("average").GetDouble() == 3.0, $"{name}: sample ratings leaked into the average");   // exactly the real 3 stars
            Assert.Equal(1, after.GetProperty("count").GetInt32());
            Assert.Equal(before.GetProperty("sampleCount").GetInt32(), after.GetProperty("sampleCount").GetInt32());            // the sample side did not move
            Assert.Equal(before.GetProperty("sampleAverage").GetDouble(), after.GetProperty("sampleAverage").GetDouble());
        }
    }

    [Fact]
    public async Task Several_real_ratings_average_correctly_next_to_the_sample_ones()
    {
        using var f = new AppFactory();
        var stars = new[] { 5.0, 4.5, 1.0, 2.5 };
        for (var i = 0; i < stars.Length; i++)
            Assert.Equal(HttpStatusCode.Created, (await Community.Rate(await Api.UserAsync(f, $"multi_rater{i}"), "movie", 27205, stars[i])).StatusCode);

        var c = (await Community.Get(f.NewClient(), "movie", 27205)).GetProperty("community");
        Assert.Equal(Math.Round(stars.Average(), 1), c.GetProperty("average").GetDouble());         // (5 + 4.5 + 1 + 2.5) / 4 = 3.25 -> 3.3 (real only)
        Assert.Equal(4, c.GetProperty("count").GetInt32());
        Assert.Equal(7, c.GetProperty("sampleCount").GetInt32());                                    // Inception's seven sample ratings, reported apart

        var html = await f.NewClient().GetStringAsync("/title/movie/27205");
        Assert.Contains($"<span id=\"stat-avg\">{Math.Round(stars.Average(), 1).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}</span>", html);
        Assert.Contains("<b id=\"stat-count\">4</b>", html);
        Assert.Contains("<span id=\"stat-sample-n\">7</span>", html);
    }

    [Fact]
    public async Task Sample_reviews_and_their_star_ratings_stay_visible_and_labelled()
    {
        using var f = new AppFactory();
        var d = await Community.Get(f.NewClient(), "movie", 27205);
        var reviews = d.GetProperty("reviews").EnumerateArray().ToList();
        Assert.Equal(6, reviews.Count);                                                               // all six sample reviews are still listed
        Assert.All(reviews, r =>
        {
            Assert.True(r.GetProperty("author").GetProperty("isSample").GetBoolean());                // each one flagged Sample
            Assert.True(r.GetProperty("rating").GetDouble() is >= 0.5 and <= 5);                      // and still shows its author's stars
        });
        Assert.Equal(JsonValueKind.Null, d.GetProperty("community").GetProperty("average").ValueKind);   // while the real average stays empty
    }

    [Fact]
    public async Task A_title_without_sample_ratings_behaves_exactly_as_before()
    {
        using var f = new TmdbConfiguredFactory();
        var t = Community.NewTitle();
        foreach (var (user, stars) in new[] { ("plain_a", 4.0), ("plain_b", 3.0), ("plain_c", 3.5) })
            Assert.Equal(HttpStatusCode.Created, (await Community.Rate(await Api.UserAsync(f, user), "movie", t, stars)).StatusCode);

        var c = (await Community.Get(f.NewClient(), "movie", t)).GetProperty("community");
        Assert.Equal(3.5, c.GetProperty("average").GetDouble());
        Assert.Equal(3, c.GetProperty("count").GetInt32());
        Assert.Equal(0, c.GetProperty("sampleCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, c.GetProperty("sampleAverage").ValueKind);
        var html = await f.NewClient().GetStringAsync($"/title/movie/{t}");
        Assert.Contains("<span id=\"stat-avg\">3.5</span>", html);
        Assert.Contains("id=\"stat-sample\" hidden", html);                                           // no sample line when there are no sample ratings
    }

    [Fact]
    public async Task The_compare_feature_uses_real_ratings_only_and_says_how_many_sample_ones_were_left_out()
    {
        using var f = new AppFactory();
        var me = await Api.UserAsync(f, "cmp_rater");
        async Task<string[]> Values()
        {
            var res = await Api.SendAsync(me, HttpMethod.Post, "/api/ai/compare", new { titles = new[] { new { id = 27205, type = "movie" }, new { id = 157336, type = "movie" } } });
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            var row = body.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("key").GetString() == "community_rating");
            return row.GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToArray();
        }
        Assert.Equal(new[] { "No ratings yet", "No ratings yet" }, await Values());                   // only sample ratings exist: none is shown as a rating

        await Community.Rate(me, "movie", 27205, 2); await Community.Rate(me, "movie", 157336, 4);
        Assert.Equal(new[] { "2.0/5 (1 rating; 7 sample not counted)", "4.0/5 (1 rating; 7 sample not counted)" }, await Values());
    }
}