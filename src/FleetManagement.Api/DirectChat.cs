using FleetManagement.Models;
using FleetManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class DirectChat
{
    internal static IQueryable<User> Staff(FleetDbContext db) =>
        db.Users.Where(u => u.Role.Name == "Механик" || u.Role.Name == "Администратор" || u.Role.Name == "Диспетчер");

    private static IQueryable<DirectMessage> Pair(FleetDbContext db,int me,int peer) =>
        db.DirectMessages.Where(m => m.SenderUserId == me && m.RecipientUserId == peer ||
            m.SenderUserId == peer && m.RecipientUserId == me);

    public static void MapDirect(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/direct").RequireAuthorization(new AuthorizeAttribute {
            Roles = "Администратор,Диспетчер,Механик" });
        group.MapGet("",async (FleetDbContext db, UserSession session,CancellationToken ct) =>
        {
            var me = session.Current!.UserId;
            return await Staff(db).Where(u => u.UserId != me).Select(u => new {
                u.UserId, name = u.LastName + " " + u.FirstName, role = u.Role.Name,
                unread = db.DirectMessages.Count(m => m.SenderUserId == u.UserId &&
                    m.RecipientUserId == me && m.ReadAtUtc == null),
                latest = db.DirectMessages.Where(m => m.SenderUserId == me && m.RecipientUserId == u.UserId ||
                    m.SenderUserId == u.UserId && m.RecipientUserId == me).Max(m => (int?)m.MessageId)
            }).OrderByDescending(x => x.latest).ThenBy(x => x.name).ToListAsync(ct);
        });
        var thread = group.MapGroup("/{peer:int:min(1)}/messages");
        thread.MapGet("",History);
        thread.MapPost("",Send).RequireRateLimiting("messages");
        thread.MapPut("/read",Read);
    }

    private static async Task<IResult> History(int peer,int? before,int? after,FleetDbContext db,
        UserSession session,CancellationToken ct,int size=40)
    {
        if (size is <1 or >100 || before <= 0 || after < 0 || before != null && after != null)
            return Results.BadRequest();
        var me = session.Current!.UserId;
        if (me == peer || !await Staff(db).AnyAsync(u => u.UserId == peer,ct)) return Results.NotFound();
        var query = Pair(db,me,peer);
        var unread = await query.CountAsync(m => m.RecipientUserId == me && m.ReadAtUtc == null,ct);
        var lastRead = await query.Where(m => m.RecipientUserId == me && m.ReadAtUtc != null)
            .MaxAsync(m => (int?)m.MessageId,ct) ?? 0;
        if (before != null) query = query.Where(m => m.MessageId < before);
        if (after != null) query = query.Where(m => m.MessageId > after);
        var ordered = after == null ? query.OrderByDescending(m => m.MessageId) : query.OrderBy(m => m.MessageId);
        var items = await ordered.Take(size+1).Select(m => new {
            m.MessageId,m.SenderUserId,m.Text,m.CreatedAtUtc,
            sender = db.Users.Where(u => u.UserId == m.SenderUserId).Select(u => u.LastName+" "+u.FirstName).FirstOrDefault()
        }).ToListAsync(ct);
        var more = items.Count > size;
        if (more) items.RemoveAt(size);
        if (after == null) items.Reverse();
        return Results.Ok(new {items,more,unread,lastRead});
    }

    private static async Task<IResult> Send(int peer,RequestChat.SendMessage input,FleetDbContext db,
        UserSession session,RequestEvents events,CancellationToken ct)
    {
        var me = session.Current!.UserId;
        var text = input.Text?.Trim();
        if (input.ClientMessageId == Guid.Empty || string.IsNullOrEmpty(text) || input.Text!.Length > 2000 ||
            text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) return Results.BadRequest();
        if (me == peer) return Results.NotFound();
        var msg = new DirectMessage {SenderUserId=me,RecipientUserId=peer,Text=text,
            ClientMessageId=input.ClientMessageId,CreatedAtUtc=DateTimeOffset.UtcNow};
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var low = Math.Min(me,peer);
            var high = Math.Max(me,peer);
            // Both directions use the same lock order, keeping IDs in commit order.
            foreach (var id in new[]{low,high})
                await db.Database.SqlQuery<int>($"SELECT UserId AS [Value] FROM dbo.Users WITH (UPDLOCK) WHERE UserId={id}").ToListAsync(ct);
            if (!await Staff(db).AnyAsync(u => u.UserId == peer,ct)) return Results.NotFound();
            var old = await db.DirectMessages.SingleOrDefaultAsync(m =>
                m.SenderUserId == me && m.ClientMessageId == input.ClientMessageId,ct);
            if (old != null) return old.RecipientUserId == peer && old.Text == text
                ? Results.Ok(new {old.MessageId}) : Results.Conflict();
            db.DirectMessages.Add(msg);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        await events.Direct(me,peer);
        return Results.Ok(new {msg.MessageId});
    }

    private static async Task<IResult> Read(int peer,RequestChat.MarkRead input,FleetDbContext db,
        UserSession session,CancellationToken ct)
    {
        var me = session.Current!.UserId;
        if (!await Staff(db).AnyAsync(u => u.UserId == peer,ct)) return Results.NotFound();
        if (!await Pair(db,me,peer).AnyAsync(m => m.MessageId == input.MessageId,ct)) return Results.BadRequest();
        await db.DirectMessages.Where(m => m.RecipientUserId == me && m.SenderUserId == peer &&
            m.MessageId <= input.MessageId && m.ReadAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.ReadAtUtc,DateTimeOffset.UtcNow),ct);
        return Results.NoContent();
    }
}
