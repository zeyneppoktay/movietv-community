using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

/// <summary>Shared helpers for the member directory / follow tests (direct database setup against the factory's throwaway SQLite file).</summary>
internal sealed class MembersKit
{
    private readonly AppFactory _f;
    public MembersKit(AppFactory f) => _f = f;

    public AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    /// <summary>Registers (signs in) a member through the real form and sets the profile flag. Display name is "Test {name}".</summary>
    public async Task<HttpClient> MemberAsync(string name, bool isPublic)
    {
        var c = await Api.UserAsync(_f, name);
        await SetPublicAsync(name, isPublic);
        return c;
    }

    public async Task SetPublicAsync(string name, bool isPublic)
    {
        using var db = NewDb();
        var u = await db.Users.SingleAsync(x => x.UserName == name);
        u.IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
    }

    public async Task<string> IdOf(string name)
    {
        using var db = NewDb();
        return await db.Users.Where(u => u.UserName == name).Select(u => u.Id).SingleAsync();
    }

    public async Task<string> AddUserAsync(string name, bool isPublic, bool isSample, string? displayName = null, string? bio = null)
    {
        using var db = NewDb();
        var u = new ApplicationUser
        {
            UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = name + "@example.com", NormalizedEmail = (name + "@example.com").ToUpperInvariant(),
            DisplayName = displayName ?? "Display " + name, Bio = bio ?? "Bio of " + name, IsProfilePublic = isPublic, IsSample = isSample, SecurityStamp = Guid.NewGuid().ToString(),
        };
        db.Users.Add(u);
        await db.SaveChangesAsync();
        return u.Id;
    }

    public async Task AddFollowAsync(string followerId, string followeeId, DateTime? when = null)
    {
        using var db = NewDb();
        db.Follows.Add(new Follow { FollowerId = followerId, FolloweeId = followeeId, CreatedUtc = when ?? DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    public async Task<int> RowCount(string followerId, string followeeId)
    {
        using var db = NewDb();
        return await db.Follows.CountAsync(f => f.FollowerId == followerId && f.FolloweeId == followeeId);
    }

    public static Task<HttpResponseMessage> Follow(HttpClient c, string target) => Api.SendAsync(c, HttpMethod.Post, "/api/follow/" + target);
    public static Task<HttpResponseMessage> Unfollow(HttpClient c, string target) => Api.SendAsync(c, HttpMethod.Delete, "/api/follow/" + target);
    public static Task<JsonElement> Json(HttpClient c, string url) => c.GetFromJsonAsync<JsonElement>(url);
    public static IEnumerable<string> Names(JsonElement items) => items.EnumerateArray().Select(i => i.GetProperty("userName").GetString()!);
}
