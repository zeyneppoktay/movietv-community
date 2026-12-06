using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Social;

namespace MovieTV.Tests;

/// <summary>Phase A regression tests for reviewer finding L-7: ONE definition of "who may see whom", translated to SQL, used everywhere.</summary>
public class VisibilityTests : IClassFixture<ProductionDiFactory>
{
    private readonly ProductionDiFactory _f;
    public VisibilityTests(ProductionDiFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    [Theory]
    //        sample public self   expected
    [InlineData(true,  false, false, true)]    // sample members are public demo data
    [InlineData(false, true,  false, true)]    // public real member
    [InlineData(false, false, true,  true)]    // a private member sees themselves
    [InlineData(false, false, false, false)]   // a private member is invisible to everyone else
    [InlineData(true,  true,  true,  true)]
    public void IsVisible_follows_the_rule(bool sample, bool isPublic, bool self, bool expected)
    {
        var viewer = self ? "me" : "someone-else";
        Assert.Equal(expected, Visibility.IsVisible(sample, isPublic, "me", viewer));
    }

    [Fact]
    public void An_anonymous_viewer_is_never_self_and_sees_only_sample_and_public_members()
    {
        Assert.True(Visibility.IsVisible(false, true, "m", null));
        Assert.True(Visibility.IsVisible(true, false, "m", ""));
        Assert.False(Visibility.IsVisible(false, false, "m", null));
        Assert.False(Visibility.IsVisible(false, false, "", ""));   // even an empty id never matches an empty viewer
    }

    // The same rule, translated to SQL by EF Core, against the real migrated schema.
    private sealed record Seeded(string Sample, string Public, string Private, string Other, string Tag);

    private async Task<Seeded> SeedAsync()
    {
        _ = _f.Services;   // start the real app host once: its seeder applies the migrations to this test's temporary database
        var tag = "vis" + Guid.NewGuid().ToString("N")[..8];
        using var db = NewDb();
        ApplicationUser U(string role, bool sample, bool isPublic) => new()
        {
            UserName = $"{tag}_{role}", NormalizedUserName = $"{tag}_{role}".ToUpperInvariant(), Email = $"{tag}_{role}@example.invalid",
            NormalizedEmail = $"{tag}_{role}@example.invalid".ToUpperInvariant(), DisplayName = role, IsSample = sample, IsProfilePublic = isPublic,
            SecurityStamp = Guid.NewGuid().ToString(),
        };
        var (s, p, v, o) = (U("sample", true, false), U("public", false, true), U("private", false, false), U("otherprivate", false, false));
        db.Users.AddRange(s, p, v, o);
        await db.SaveChangesAsync();
        return new Seeded(s.Id, p.Id, v.Id, o.Id, tag);
    }

    [Fact]
    public async Task Members_filter_returns_exactly_the_visible_members_for_each_viewer()
    {
        var x = await SeedAsync();
        using var db = NewDb();
        async Task<string[]> For(string? viewer) =>
            (await db.Users.AsNoTracking().Where(u => u.UserName!.StartsWith(x.Tag)).Where(Visibility.Members(viewer)).Select(u => u.DisplayName).ToListAsync())
            .OrderBy(n => n).ToArray();

        Assert.Equal(new[] { "public", "sample" }, await For(null));                                  // anonymous
        Assert.Equal(new[] { "private", "public", "sample" }, await For(x.Private));                  // a private member also sees themselves
        Assert.Equal(new[] { "otherprivate", "public", "sample" }, await For(x.Other));
        Assert.Equal(new[] { "public", "sample" }, await For("not-a-user-id"));
    }

    [Fact]
    public async Task Of_applies_the_same_rule_to_the_member_behind_a_follow_or_a_review()
    {
        var x = await SeedAsync();
        using var db = NewDb();
        // Everyone follows the public member, and the public member follows everyone.
        foreach (var id in new[] { x.Sample, x.Private, x.Other })
        {
            db.Follows.Add(new Follow { FollowerId = id, FolloweeId = x.Public });
            db.Follows.Add(new Follow { FollowerId = x.Public, FolloweeId = id });
        }
        foreach (var id in new[] { x.Sample, x.Public, x.Private, x.Other })
            db.Reviews.Add(new Review { UserId = id, TmdbId = 100, MediaType = MediaType.Movie, Title = "T", Body = "B" });
        await db.SaveChangesAsync();

        async Task<int> Followers(string? viewer) => await db.Follows.AsNoTracking().Where(f => f.FolloweeId == x.Public).Where(Visibility.Of<Follow>(f => f.Follower, viewer)).CountAsync();
        async Task<int> Following(string? viewer) => await db.Follows.AsNoTracking().Where(f => f.FollowerId == x.Public).Where(Visibility.Of<Follow>(f => f.Followee, viewer)).CountAsync();
        async Task<int> Reviews(string? viewer) => await db.Reviews.AsNoTracking().Where(r => r.User.UserName!.StartsWith(x.Tag)).Where(Visibility.Of<Review>(r => r.User, viewer)).CountAsync();

        Assert.Equal(1, await Followers(null));         // only the sample follower
        Assert.Equal(2, await Followers(x.Private));    // sample + themselves
        Assert.Equal(1, await Following(null));
        Assert.Equal(2, await Following(x.Other));
        Assert.Equal(2, await Reviews(null));           // sample + public
        Assert.Equal(3, await Reviews(x.Private));      // + their own
        Assert.Equal(3, await Reviews(x.Other));
    }

    [Fact]
    public async Task Recent_reviews_are_read_through_the_interface_with_the_same_rule_and_never_include_removed_reviews()
    {
        var x = await SeedAsync();
        using (var db = NewDb())
        {
            db.Reviews.Add(new Review { UserId = x.Private, TmdbId = 1, MediaType = MediaType.Movie, Title = "Private movie", Body = "visible only to the author" });
            db.Reviews.Add(new Review { UserId = x.Public, TmdbId = 2, MediaType = MediaType.Movie, Title = "Public movie", Body = "hello" });
            db.Reviews.Add(new Review { UserId = x.Public, TmdbId = 3, MediaType = MediaType.Movie, Title = "Removed movie", Body = "gone", IsRemoved = true });
            await db.SaveChangesAsync();
        }
        using var scope = _f.Services.CreateScope();
        var profiles = scope.ServiceProvider.GetRequiredService<IPublicProfileService>();   // the production registration

        var publicReviews = await profiles.GetRecentReviewsAsync(null, $"{x.Tag}_public");
        Assert.Equal(new[] { "Public movie" }, publicReviews.Select(r => r.Title));          // the removed one is excluded

        Assert.Empty(await profiles.GetRecentReviewsAsync(null, $"{x.Tag}_private"));          // invisible to an anonymous viewer
        Assert.Empty(await profiles.GetRecentReviewsAsync(x.Other, $"{x.Tag}_private"));       // ...and to another private member
        Assert.Single(await profiles.GetRecentReviewsAsync(x.Private, $"{x.Tag}_private"));    // visible to the author
        Assert.Empty(await profiles.GetRecentReviewsAsync(null, "no_such_member"));
    }

    // ------------------------------------------------------------------ guard: the rule must not be copied again
    [Fact]
    public void The_visibility_rule_is_written_only_in_Visibility_cs()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MovieTV.slnx"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the solution root (MovieTV.slnx) to scan the source for copies of the visibility rule.");

        var copy = new Regex(@"IsSample\s*\|\|\s*\S*IsProfilePublic|IsProfilePublic\s*\|\|\s*\S*IsSample", RegexOptions.Compiled);
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(dir!.FullName, "src", "MovieTV.Web"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(dir.FullName, file);
            if (rel.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || rel.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            if (Path.GetFileName(file) == "Visibility.cs") continue;
            var n = 0;
            foreach (var line in File.ReadLines(file))
            {
                n++;
                if (line.TrimStart().StartsWith("//")) continue;   // comments may describe the rule
                if (copy.IsMatch(line)) offenders.Add($"{rel}:{n}");
            }
        }
        Assert.True(offenders.Count == 0, "The visibility rule is written outside Services/Social/Visibility.cs: " + string.Join(", ", offenders));
    }
}
