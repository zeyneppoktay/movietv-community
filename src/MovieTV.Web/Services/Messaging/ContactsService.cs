using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Models.Messaging
{
    /// <summary>One followed member in the inbox's "Following" section. <c>CanMessage</c> is decided by the server; the page only shows it.</summary>
    public sealed record ContactDto(string UserName, string DisplayName, bool IsFictional, bool CanMessage, int? ConversationId);

    /// <summary><c>ViewerCanStart</c> is false when the caller's own profile is private (nobody can then be started from the list).</summary>
    public sealed record ContactPage(bool ViewerCanStart, IReadOnlyList<ContactDto> Items, int Page, int PageSize, int Total);
}

namespace MovieTV.Web.Services.Messaging
{
    public interface IContactsService
    {
        /// <summary>The members the caller follows (visible to the caller, not blocked in either direction), A to Z by user name.</summary>
        Task<ContactPage> ListAsync(string userId, int page, int pageSize, CancellationToken ct = default);
    }

    /// <summary>
    /// Reads who the caller follows so the inbox can offer them as people to talk to. It only READS follows: following someone never
    /// creates a conversation, and the usual rules still decide who may be messaged (both profiles public, a real member, not blocked).
    /// A followed fictional character is listed but can never be messaged; a pair that already talks can always be opened.
    /// </summary>
    public sealed class ContactsService : IContactsService
    {
        private readonly AppDbContext _db;
        public ContactsService(AppDbContext db) => _db = db;

        public async Task<ContactPage> ListAsync(string userId, int page, int pageSize, CancellationToken ct = default)
        {
            page = Math.Clamp(page, 1, 10000);
            pageSize = pageSize <= 0 ? MessagingLimits.DefaultPageSize : Math.Min(pageSize, MessagingLimits.MaxPageSize);

            var q = _db.Follows.AsNoTracking()
                .Where(f => f.FollowerId == userId)
                .Where(Visibility.Of<Follow>(f => f.Followee, userId))                    // someone who turned private since is no longer listed
                .Where(f => !_db.MemberBlocks.Any(b => (b.BlockerId == userId && b.BlockedId == f.FolloweeId)
                                                    || (b.BlockerId == f.FolloweeId && b.BlockedId == userId)));   // a block hides the pair, both ways, without saying so

            var total = await q.CountAsync(ct);
            var rows = await q.OrderBy(f => f.Followee.UserName).Skip((page - 1) * pageSize).Take(pageSize)
                .Select(f => new { f.FolloweeId, f.Followee.UserName, f.Followee.DisplayName })
                .ToListAsync(ct);

            var ids = rows.Select(r => r.FolloweeId).ToList();
            // Which of them are REAL members (messaging's one definition of "can be a target" decides; this file never tests the flags itself).
            var real = (await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Where(MessagingEligibility.NotSampleNotSelf(userId))
                .Select(u => u.Id).ToListAsync(ct)).ToHashSet();
            var existing = await _db.Conversations.AsNoTracking().Where(ConversationPair.Participant(userId))
                .Where(c => ids.Contains(c.UserLowId) || ids.Contains(c.UserHighId))
                .Select(c => new { c.Id, c.UserLowId, c.UserHighId }).ToListAsync(ct);
            var byOther = existing.ToDictionary(c => c.UserLowId == userId ? c.UserHighId : c.UserLowId, c => c.Id);

            var canStart = await MessagingQueries.CanInitiateAsync(_db, userId, ct);
            var items = rows.Select(r =>
            {
                int? conv = byOther.TryGetValue(r.FolloweeId, out var id) ? id : null;
                var isReal = real.Contains(r.FolloweeId);
                return new ContactDto(r.UserName ?? string.Empty, r.DisplayName, !isReal, conv is not null || (canStart && isReal), conv);
            }).ToList();
            return new ContactPage(canStart, items, page, pageSize, total);
        }
    }
}
