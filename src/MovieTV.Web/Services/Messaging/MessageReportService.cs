using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Services.Messaging;

/// <summary>
/// Reports of single received messages. A report stores a snapshot of that one message and nothing else of the conversation, and the
/// administrator views are built only from the report's own columns (no conversation id, no message id, no neighbouring messages).
/// </summary>
public sealed class MessageReportService : IMessageReportService
{
    private static readonly string[] ReasonNames = Enum.GetNames<ReportReason>();

    private readonly AppDbContext _db;

    public MessageReportService(AppDbContext db) => _db = db;

    public async Task<ReportResult> ReportAsync(string userId, int conversationId, int messageId, ReportMessageRequest request, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();
        var reasonText = (request.Reason ?? string.Empty).Trim();
        var reasonName = ReasonNames.FirstOrDefault(n => string.Equals(n, reasonText, StringComparison.OrdinalIgnoreCase));   // names only: "1" or "99" are not reasons
        if (reasonName is null) errors["reason"] = "Choose a reason: " + string.Join(", ", ReasonNames) + ".";

        var note = (request.Note ?? string.Empty).Trim();
        if (note.Length > MessagingLimits.MaxNoteLength) errors["note"] = $"A note can be at most {MessagingLimits.MaxNoteLength} characters.";
        else if (note.Length > 0 && ProfileTextRules.CheckMessage(note) is { } noteProblem) errors["note"] = noteProblem.Replace("A message", "A note");
        if (errors.Count > 0) return new ReportResult(ReportOutcome.Invalid, errors);

        var conv = await MessagingQueries.FindParticipantConversationAsync(_db, userId, conversationId, ct);
        if (conv is null) return new ReportResult(ReportOutcome.NotFound);
        var msg = await _db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId && m.ConversationId == conv.Id, ct);
        // Only a received message that still exists can be reported (the sender's own and unsent ones answer like an unknown id).
        if (msg is null || msg.SenderId == userId || msg.DeletedUtc is not null) return new ReportResult(ReportOutcome.NotFound);

        if (await _db.MessageReports.AnyAsync(r => r.ReporterId == userId && r.MessageId == msg.Id, ct)) return new ReportResult(ReportOutcome.AlreadyReported);

        var senderName = await _db.Users.Where(u => u.Id == msg.SenderId).Select(u => u.UserName).FirstAsync(ct) ?? string.Empty;
        _db.MessageReports.Add(new MessageReport
        {
            MessageId = msg.Id,
            ReporterId = userId,
            ReportedUserId = msg.SenderId,
            SnapshotBody = msg.Body,
            SnapshotSentUtc = msg.CreatedUtc,
            SnapshotSenderUserName = senderName,
            Reason = Enum.Parse<ReportReason>(reasonName!),
            Note = note.Length == 0 ? null : note,
        });
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();      // a parallel duplicate: the unique (reporter, message) index kept it to one row
            if (!await _db.MessageReports.AnyAsync(r => r.ReporterId == userId && r.MessageId == msg.Id, ct)) throw;
            return new ReportResult(ReportOutcome.AlreadyReported);
        }
        return new ReportResult(ReportOutcome.Created);
    }

    public async Task<AdminMessageReportPage> ListAsync(string status, int page, int pageSize, CancellationToken ct = default)
    {
        pageSize = pageSize <= 0 ? MessagingLimits.DefaultPageSize : MessagingQueries.Clamp(pageSize, 1, MessagingLimits.MaxPageSize);
        page = Math.Max(page, 1);
        var q = _db.MessageReports.AsNoTracking().AsQueryable();
        switch ((status ?? "all").Trim().ToLowerInvariant())
        {
            case "open": q = q.Where(r => r.Status == ReportStatus.Open); break;
            case "dismissed": q = q.Where(r => r.Status == ReportStatus.Dismissed); break;
            case "actioned": q = q.Where(r => r.Status == ReportStatus.ActionTaken); break;
        }
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new { Report = r, Reporter = r.Reporter.UserName }).ToListAsync(ct);
        return new AdminMessageReportPage(rows.Select(x => ToDto(x.Report, x.Reporter ?? string.Empty)).ToList(), page, pageSize, total);
    }

    public async Task<ResolveResult> ResolveAsync(string adminUserName, int reportId, ResolveReportRequest request, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();
        var outcome = (request.Outcome ?? string.Empty).Trim().ToLowerInvariant();
        if (outcome is not ("dismissed" or "actioned")) errors["outcome"] = "Outcome must be dismissed or actioned.";
        var note = (request.Note ?? string.Empty).Trim();
        if (note.Length > MessagingLimits.MaxNoteLength) errors["note"] = $"A note can be at most {MessagingLimits.MaxNoteLength} characters.";
        else if (note.Length > 0 && ProfileTextRules.CheckMessage(note) is { } problem) errors["note"] = problem.Replace("A message", "A note");
        if (errors.Count > 0) return new ResolveResult(ResolveOutcome.Invalid, Errors: errors);

        var report = await _db.MessageReports.Include(r => r.Reporter).FirstOrDefaultAsync(r => r.Id == reportId, ct);
        if (report is null) return new ResolveResult(ResolveOutcome.NotFound);
        if (report.Status != ReportStatus.Open) return new ResolveResult(ResolveOutcome.AlreadyResolved, ToDto(report, report.Reporter.UserName ?? string.Empty));

        report.Status = outcome == "dismissed" ? ReportStatus.Dismissed : ReportStatus.ActionTaken;
        report.ReviewedBy = adminUserName.Length > 256 ? adminUserName[..256] : adminUserName;
        report.ReviewedUtc = DateTime.UtcNow;
        report.ResolutionNote = note.Length == 0 ? null : note;
        await _db.SaveChangesAsync(ct);
        return new ResolveResult(ResolveOutcome.Ok, ToDto(report, report.Reporter.UserName ?? string.Empty));
    }

    private static AdminMessageReportDto ToDto(MessageReport r, string reporterUserName) => new(
        r.Id, r.Reason.ToString(), r.Note, reporterUserName, r.SnapshotSenderUserName,
        r.SnapshotBody, MessagingQueries.Utc(r.SnapshotSentUtc), MessagingQueries.Utc(r.CreatedUtc),
        r.Status switch { ReportStatus.Dismissed => "dismissed", ReportStatus.ActionTaken => "actioned", _ => "open" },
        r.ReviewedBy, r.ReviewedUtc is { } t ? MessagingQueries.Utc(t) : null, r.ResolutionNote);
}
