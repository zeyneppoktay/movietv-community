using System.Net;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;

namespace MovieTV.Tests;

/// <summary>Phase A regression tests (reviewer findings L-1 and L-2) against the real app and database.</summary>
public class StabilizationHttpTests : IClassFixture<ProductionDiFactory>
{
    private readonly ProductionDiFactory _f;
    public StabilizationHttpTests(ProductionDiFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    private async Task SetPublicAsync(string name, bool isPublic)
    {
        using var db = NewDb();
        (await db.Users.SingleAsync(u => u.UserName == name)).IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ L-1: the no-JavaScript note and what really happens
    [Fact]
    public async Task L1_the_noscript_note_says_nothing_is_saved_and_no_longer_claims_nothing_is_sent()
    {
        var c = await Api.UserAsync(_f, "a1_alice");
        var html = await c.GetStringAsync("/Profile/Settings");
        Assert.Contains("Without it, nothing will be saved.", html);
        Assert.DoesNotContain("Nothing is sent", html);
    }

    [Fact]
    public async Task L1_a_form_post_without_javascript_is_rejected_and_saves_nothing()
    {
        var c = await Api.UserAsync(_f, "a1_bob");
        async Task<string> Snapshot() { using var db = NewDb(); return await db.Users.Where(u => u.UserName == "a1_bob").Select(u => u.DisplayName + "|" + u.Bio + "|" + u.IsProfilePublic).SingleAsync(); }
        var before = await Snapshot();

        // Exactly what a browser sends when the script has not loaded and the form is submitted (no antiforgery header: only JS adds it).
        var res = await c.PostAsync("/Profile/Settings", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["displayName"] = "Changed Without JS", ["bio"] = "secret bio text", ["isProfilePublic"] = "true",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);                    // observed: antiforgery rejects it
        Assert.Equal(before, await Snapshot());
        Assert.DoesNotContain("secret", res.RequestMessage!.RequestUri!.ToString());   // the values travel in the body, never in a URL

        // Even with a valid antiforgery header there is still no POST action to handle it: 405, and nothing is saved.
        var withToken = await Api.SendAsync(c, HttpMethod.Post, "/Profile/Settings", new { displayName = "Changed Without JS" });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, withToken.StatusCode);
        Assert.Equal(before, await Snapshot());
    }

    // ------------------------------------------------------------------ L-2: no-store on the JSON GET endpoints
    [Fact]
    public async Task L2_the_settings_json_is_never_cacheable()
    {
        var c = await Api.UserAsync(_f, "a2_alice");
        var res = await c.GetAsync("/api/profile/settings");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.CacheControl?.NoStore == true, "Cache-Control: no-store expected, got: " + res.Headers.CacheControl);
    }

    [Theory]
    [InlineData("followers")]
    [InlineData("following")]
    public async Task L2_the_follow_lists_are_never_cacheable(string kind)
    {
        await Api.UserAsync(_f, "a2_bob_" + kind);
        await SetPublicAsync("a2_bob_" + kind, true);
        var anon = _f.CreateClient(new() { AllowAutoRedirect = false });

        var ok = await anon.GetAsync($"/api/follow/a2_bob_{kind}/{kind}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True(ok.Headers.CacheControl?.NoStore == true, "Cache-Control: no-store expected on 200, got: " + ok.Headers.CacheControl);

        var notFound = await anon.GetAsync($"/api/follow/a2_no_such_member/{kind}");   // the 404 must not be cacheable either
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.True(notFound.Headers.CacheControl?.NoStore == true, "Cache-Control: no-store expected on 404, got: " + notFound.Headers.CacheControl);
    }
}
