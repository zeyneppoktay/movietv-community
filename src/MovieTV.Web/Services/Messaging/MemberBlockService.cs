using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Services.Messaging;

/// <summary>
/// "I do not want to hear from this member." Blocking is stored per direction; it never deletes anything. Repeating a block or unblock is a
/// success with Changed = false. Targets the caller may not see (unknown, private, sample) answer the same generic NotFound as following.
/// </summary>
public sealed class MemberBlockService : IMemberBlockService
{
    private readonly AppDbContext _db;

    public MemberBlockService(AppDbContext db) => _db = db;

    public async Task<BlockResult> BlockAsync(string userId, string targetUserName, CancellationToken ct = default)
    {
        var norm = MessagingQueries.Normalize(targetUserName);
        if (norm.Length is 0 or > 256) return new BlockResult(BlockOutcome.NotFound, false, false);
        if (await IsSelfAsync(userId, norm, ct)) return new BlockResult(BlockOutcome.SelfBlock, false, false);

        var targetId = await _db.Users.Where(u => u.NormalizedUserName == norm)
            .Where(Visibility.Members(userId)).Where(MessagingEligibility.NotSampleNotSelf(userId))
            .Select(u => u.Id).FirstOrDefaultAsync(ct);
        // A member I already talk to stays blockable even after they made their profile private (the conversation history is preserved).
        targetId ??= await _db.Users.Where(u => u.NormalizedUserName == norm).Where(MessagingEligibility.NotSampleNotSelf(userId))
            .Where(u => _db.Conversations.Any(c => (c.UserLowId == userId && c.UserHighId == u.Id) || (c.UserHighId == userId && c.UserLowId == u.Id)))
            .Select(u => u.Id).FirstOrDefaultAsync(ct);
        if (targetId is null) return new BlockResult(BlockOutcome.NotFound, false, false);

        if (await _db.MemberBlocks.AnyAsync(b => b.BlockerId == userId && b.BlockedId == targetId, ct)) return new BlockResult(BlockOutcome.Ok, true, false);
        _db.MemberBlocks.Add(new MemberBlock { BlockerId = userId, BlockedId = targetId });
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();      // a parallel request blocked first: the unique pair index kept it to one row
            if (!await _db.MemberBlocks.AnyAsync(b => b.BlockerId == userId && b.BlockedId == targetId, ct)) throw;
            return new BlockResult(BlockOutcome.Ok, true, false);
        }
        return new BlockResult(BlockOutcome.Ok, true, true);
    }

    public async Task<BlockResult> UnblockAsync(string userId, string targetUserName, CancellationToken ct = default)
    {
        var norm = MessagingQueries.Normalize(targetUserName);
        if (norm.Length is 0 or > 256) return new BlockResult(BlockOutcome.NotFound, false, false);
        if (await IsSelfAsync(userId, norm, ct)) return new BlockResult(BlockOutcome.SelfBlock, false, false);

        // Someone I blocked stays unblockable even after they went private; anyone else must be visible to me, so a private member's
        // existence is not revealed by "unblocking" them.
        var targetId = await _db.Users.Where(u => u.NormalizedUserName == norm)
            .Where(u => _db.MemberBlocks.Any(b => b.BlockerId == userId && b.BlockedId == u.Id))
            .Select(u => u.Id).FirstOrDefaultAsync(ct);
        if (targetId is null)
        {
            var visible = await _db.Users.Where(u => u.NormalizedUserName == norm).Where(Visibility.Members(userId))
                .Where(MessagingEligibility.NotSampleNotSelf(userId)).AnyAsync(ct);
            return visible ? new BlockResult(BlockOutcome.Ok, false, false) : new BlockResult(BlockOutcome.NotFound, false, false);
        }

        var row = await _db.MemberBlocks.FirstOrDefaultAsync(b => b.BlockerId == userId && b.BlockedId == targetId, ct);
        if (row is null) return new BlockResult(BlockOutcome.Ok, false, false);
        _db.MemberBlocks.Remove(row);
        await _db.SaveChangesAsync(ct);
        return new BlockResult(BlockOutcome.Ok, false, true);
    }

    public async Task<IReadOnlyList<BlockedMember>> ListAsync(string userId, CancellationToken ct = default) =>
        await _db.MemberBlocks.Where(b => b.BlockerId == userId)
            .OrderBy(b => b.Blocked.UserName)
            .Select(b => new BlockedMember(b.Blocked.UserName!, b.Blocked.DisplayName))
            .ToListAsync(ct);

    private Task<bool> IsSelfAsync(string userId, string normalizedName, CancellationToken ct) =>
        _db.Users.AnyAsync(u => u.Id == userId && u.NormalizedUserName == normalizedName, ct);
}
