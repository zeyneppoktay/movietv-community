using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Tests;

/// <summary>
/// Shared helpers for the messaging tests (service level and HTTP level). Every instance works on ONE factory, i.e. one throwaway SQLite
/// file, so each test class owns its data. Users are inserted directly (fast, no password) or registered through the real form when a
/// signed-in HTTP client is needed.
/// </summary>
internal sealed class Msg
{
    private readonly AppFactory _f;
    public Msg(AppFactory f) { _f = f; _ = f.Services; }   // start the host: migrations (and so every table) exist before the first direct insert

    public AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    public async Task<T> WithMessaging<T>(Func<IMessagingService, Task<T>> fn)
    {
        using var scope = _f.Services.CreateScope();
        return await fn(scope.ServiceProvider.GetRequiredService<IMessagingService>());
    }

    public async Task<T> WithDetails<T>(Func<IConversationDetailService, Task<T>> fn)
    {
        using var scope = _f.Services.CreateScope();
        return await fn(scope.ServiceProvider.GetRequiredService<IConversationDetailService>());
    }

    public async Task<T> WithBlocks<T>(Func<IMemberBlockService, Task<T>> fn)
    {
        using var scope = _f.Services.CreateScope();
        return await fn(scope.ServiceProvider.GetRequiredService<IMemberBlockService>());
    }

    public async Task<T> WithReports<T>(Func<IMessageReportService, Task<T>> fn)
    {
        using var scope = _f.Services.CreateScope();
        return await fn(scope.ServiceProvider.GetRequiredService<IMessageReportService>());
    }

    public async Task<T> WithContacts<T>(Func<IContactsService, Task<T>> fn)
    {
        using var scope = _f.Services.CreateScope();
        return await fn(scope.ServiceProvider.GetRequiredService<IContactsService>());
    }

    /// <summary>Inserts a member directly and returns the id.</summary>
    public async Task<string> UserAsync(string name, bool isPublic = true, bool isSample = false)
    {
        using var db = Db();
        var u = new ApplicationUser
        {
            UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = name + "@example.com", NormalizedEmail = (name + "@example.com").ToUpperInvariant(),
            DisplayName = "Display " + name, IsProfilePublic = isPublic, IsSample = isSample, SecurityStamp = Guid.NewGuid().ToString(),
        };
        db.Users.Add(u);
        await db.SaveChangesAsync();
        return u.Id;
    }

    public async Task<string> IdAsync(string name)
    {
        using var db = Db();
        return await db.Users.Where(u => u.UserName == name).Select(u => u.Id).SingleAsync();
    }

    public async Task SetPublicAsync(string name, bool isPublic)
    {
        using var db = Db();
        var u = await db.Users.SingleAsync(x => x.UserName == name);
        u.IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
    }

    /// <summary>Registers a member through the real form (signed in on the returned client) and sets the profile flag.</summary>
    public async Task<(HttpClient Client, string Id)> SignedInAsync(string name, bool isPublic = true)
    {
        var c = await Api.UserAsync(_f, name);
        await SetPublicAsync(name, isPublic);
        return (c, await IdAsync(name));
    }

    public async Task<int> ConversationAsync(string a, string b, string? startedBy = null, DateTime? createdUtc = null)
    {
        var (low, high) = ConversationPair.Canonical(a, b);
        using var db = Db();
        var c = new Conversation { UserLowId = low, UserHighId = high, StartedById = startedBy ?? a, CreatedUtc = createdUtc ?? DateTime.UtcNow, LastMessageUtc = createdUtc ?? DateTime.UtcNow };
        db.Conversations.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    }

    public async Task<int> MessageAsync(int conversationId, string senderId, string body, DateTime? whenUtc = null, string? token = null)
    {
        using var db = Db();
        var when = whenUtc ?? DateTime.UtcNow;
        var m = new Message { ConversationId = conversationId, SenderId = senderId, Body = body, CreatedUtc = when, ClientToken = token };
        db.Messages.Add(m);
        await db.SaveChangesAsync();
        var c = await db.Conversations.SingleAsync(x => x.Id == conversationId);
        c.LastMessageId = m.Id; c.LastMessageUtc = when;
        await db.SaveChangesAsync();
        return m.Id;
    }

    /// <summary>Bulk-inserts messages (one save) without touching the conversation's last-message columns.</summary>
    public async Task SeedManyAsync(int conversationId, string senderId, int count, DateTime whenUtc)
    {
        using var db = Db();
        for (var i = 0; i < count; i++)
            db.Messages.Add(new Message { ConversationId = conversationId, SenderId = senderId, Body = "seed " + i, CreatedUtc = whenUtc });
        await db.SaveChangesAsync();
    }

    public async Task BlockAsync(string blockerId, string blockedId)
    {
        using var db = Db();
        db.MemberBlocks.Add(new MemberBlock { BlockerId = blockerId, BlockedId = blockedId });
        await db.SaveChangesAsync();
    }

    public static StartConversationRequest Start(string to, string body = "Hello there", string? token = null) => new(to, body, token);
    public static SendMessageRequest Send(string body = "Hello again", string? token = null) => new(body, token);

    /// <summary>JSON request with the antiforgery header, like site.js sends it (re-export of the shared helper for brevity).</summary>
    public static Task<HttpResponseMessage> Json(HttpClient c, HttpMethod m, string url, object? body = null) => Api.SendAsync(c, m, url, body);

    public static async Task<System.Text.Json.JsonElement> ReadAsync(HttpResponseMessage r) =>
        await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();

    public static void AssertStatus(HttpStatusCode expected, HttpResponseMessage r) => Assert.Equal(expected, r.StatusCode);
}
