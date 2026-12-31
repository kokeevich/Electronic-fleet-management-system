using FleetManagement.Models;
using FleetManagement.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class RequestChat
{
    public record SendMessage(Guid ClientMessageId, string? Text);
    public record MarkRead(int MessageId);

    public static void MapChat(this RouteGroupBuilder group)
    {
        var chat = group.MapGroup("/{id:int}/messages");
        chat.MapGet("", History);
        chat.MapPost("", Send).RequireRateLimiting("messages");
        chat.MapPut("/read", Read);
    }

    public static IQueryable<RequestMessage> Unread(FleetDbContext db, int userId) =>
        db.Messages.Where(m => m.SenderUserId != userId &&
            !db.Reads.Any(x => x.RequestId == m.RequestId && x.UserId == userId && x.LastMessageId >= m.MessageId));

    private static async Task<IResult> History(int id, int? before, int? after,
        FleetDbContext db, UserSession session, CancellationToken ct, int size = 40)
    {
        if (size is < 1 or > 100 || before <= 0 || after < 0 || before != null && after != null)
            return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        if (!await Repairs.Visible(db,session).AnyAsync(r => r.RequestId == id,ct)) return Results.NotFound();
        var user = session.Current!.UserId;
        var lastRead = await db.Reads.Where(x => x.RequestId == id && x.UserId == user)
            .Select(x => x.LastMessageId).SingleOrDefaultAsync(ct);
        var unread = await Unread(db,user).CountAsync(x => x.RequestId == id,ct);
        var query = db.Messages.Where(m => m.RequestId == id);
        if (before != null) query = query.Where(m => m.MessageId < before);
        if (after != null) query = query.Where(m => m.MessageId > after);
        var ordered = after == null ? query.OrderByDescending(m => m.MessageId) : query.OrderBy(m => m.MessageId);
        // Keep the author's name in history even after an account is blocked.
        var items = await ordered.Take(size+1).Select(m => new {
            m.MessageId, m.SenderUserId, m.Text, m.CreatedAtUtc,
            sender = db.Users.IgnoreQueryFilters().Where(u => u.UserId == m.SenderUserId)
                .Select(u => u.LastName + " " + u.FirstName).FirstOrDefault()
        }).ToListAsync(ct);
        var more = items.Count > size;
        if (more) items.RemoveAt(size);
        if (after == null) items.Reverse();
        await tx.CommitAsync(ct);
        return Results.Ok(new { items, more, lastRead, unread });
    }

    // Serialize writes per request to keep message IDs in commit order and prevent reassignment mid-write.
    private static async Task<bool> Lock(int id, FleetDbContext db, UserSession session, CancellationToken ct)
    {
        var locked = await db.Database.SqlQuery<int>($"""
            SELECT RequestId AS [Value] FROM dbo.RepairRequests WITH (UPDLOCK) WHERE RequestId = {id}
            """).AnyAsync(ct);
        return locked && await Repairs.Visible(db,session).AnyAsync(r => r.RequestId == id,ct);
    }

    private static async Task<IResult> Send(int id, SendMessage input, FleetDbContext db,
        UserSession session, RequestEvents events, CancellationToken ct)
    {
        var text = input.Text?.Trim();
        if (input.ClientMessageId == Guid.Empty || string.IsNullOrEmpty(text) || input.Text!.Length > 2000 ||
            text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) return Results.BadRequest();
        var user = session.Current!.UserId;
        int messageId;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await Lock(id,db,session,ct)) return Results.NotFound();
            var existing = await db.Messages.SingleOrDefaultAsync(m =>
                m.SenderUserId == user && m.ClientMessageId == input.ClientMessageId, ct);
            if (existing != null)
                return existing.RequestId == id && existing.Text == text
                    ? Results.Ok(new { existing.MessageId }) : Results.Conflict();
            var message = new RequestMessage { RequestId = id, SenderUserId = user, Text = text,
                CreatedAtUtc = DateTimeOffset.UtcNow, ClientMessageId = input.ClientMessageId };
            db.Messages.Add(message);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 })
            { return Results.Conflict(); }
            await tx.CommitAsync(ct);
            messageId = message.MessageId;
        }
        await events.Publish(id,"message");
        return Results.Ok(new { messageId });
    }

    private static async Task<IResult> Read(int id, MarkRead input, FleetDbContext db,
        UserSession session, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Lock(id,db,session,ct)) return Results.NotFound();
        if (!await db.Messages.AnyAsync(m => m.RequestId == id && m.MessageId == input.MessageId,ct))
            return Results.BadRequest();
        var user = session.Current!.UserId;
        var read = await db.Reads.SingleOrDefaultAsync(r => r.UserId == user && r.RequestId == id,ct);
        if (read == null)
            db.Reads.Add(new MessageRead { RequestId = id, UserId = user, LastMessageId = input.MessageId });
        else if (input.MessageId > read.LastMessageId) read.LastMessageId = input.MessageId;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
