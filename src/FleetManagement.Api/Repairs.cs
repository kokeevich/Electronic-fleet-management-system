using System.Data;
using System.Text.Json.Serialization;
using FleetManagement.Models;
using FleetManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class Repairs
{
    private const string Admin = "Администратор", Dispatcher = "Диспетчер", Mechanic = "Механик";
    private const string Root = "/repair-requests";
    public record Create(int VehicleId, string? Title, string? Description,
        int? AssignedMechanicUserId = null, string? Priority = "Normal");
    public record Assignment([property: JsonRequired] int? AssignedMechanicUserId, byte[]? Version);
    public record Transition(string? Status, byte[]? Version);
    private record Card(int RequestId, int VehicleId, int CreatedByUserId, int? AssignedMechanicUserId,
        string Title, string Description, string Status, string Priority, DateTimeOffset CreatedAtUtc,
        DateTimeOffset UpdatedAtUtc, DateTimeOffset? ClosedAtUtc, byte[] Version, int Unread = 0)
    {
        public static Card From(RepairRequest r) => new(r.RequestId, r.VehicleId, r.CreatedByUserId,
            r.AssignedMechanicUserId, r.Title, r.Description, r.Status, r.Priority, r.CreatedAtUtc,
            r.UpdatedAtUtc, r.ClosedAtUtc, r.Version);
    }

    public static void MapRepairs(this RouteGroupBuilder api)
    {
        var group = api.MapGroup(Root).RequireAuthorization(new AuthorizeAttribute {
            Roles = $"{Admin},{Dispatcher},{Mechanic}" });
        group.AddEndpointFilter(async (ctx,next) =>
        {
            var result = await next(ctx);
            if (ctx.HttpContext.Request.Method is "PATCH" or "POST" &&
                result is IValueHttpResult { Value: Card card })
                await ctx.HttpContext.RequestServices.GetRequiredService<RequestEvents>().Publish(card.RequestId,"request");
            return result;
        });
        group.MapChat();
        var managers = new AuthorizeAttribute { Roles = $"{Admin},{Dispatcher}" };
        group.MapGet("", List);
        group.MapGet("/mechanics", async (FleetDbContext db, CancellationToken ct) =>
            await Mechanics(db).OrderBy(u => u.LastName).ThenBy(u => u.UserId)
                .Select(u => new { u.UserId, u.LastName, u.FirstName, u.MiddleName }).ToListAsync(ct))
            .RequireAuthorization(managers);
        group.MapGet("/{id:int}", async (int id, FleetDbContext db, UserSession session, CancellationToken ct) =>
        {
            var row = await Visible(db, session).AsNoTracking().SingleOrDefaultAsync(r => r.RequestId == id, ct);
            if (row == null) return Results.NotFound();
            var unread = await RequestChat.Unread(db,session.Current!.UserId).CountAsync(m => m.RequestId == id,ct);
            return Results.Ok(Card.From(row) with { Unread = unread });
        });
        group.MapGet("/{id:int}/history", async (int id, FleetDbContext db, UserSession session, CancellationToken ct) =>
        {
            var rows = await Visible(db, session).AsNoTracking().Where(r => r.RequestId == id)
                .SelectMany(r => r.History).OrderBy(h => h.HistoryId).ToListAsync(ct);
            return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows);
        });
        group.MapGet("/{id:int}/audit", async (int id, FleetDbContext db, CancellationToken ct) =>
        {
            var audit = await db.RepairRequests.AsNoTracking().Where(r => r.RequestId == id)
                .Select(r => new {
                    history = r.History.OrderBy(h => h.HistoryId).ToList(),
                    assignments = r.Assignments.OrderBy(a => a.AssignmentId).ToList()
                }).AsSplitQuery().SingleOrDefaultAsync(ct);
            return audit == null ? Results.NotFound() : Results.Ok(audit);
        }).RequireAuthorization(new AuthorizeAttribute { Roles = Admin });
        group.MapPost("", Add).RequireAuthorization(managers);
        group.MapPatch("/{id:int}/assignment", Assign).RequireAuthorization(managers);
        group.MapPatch("/{id:int}/status", ChangeStatus);
    }

    private static IQueryable<User> Mechanics(FleetDbContext db) =>
        db.Users.Where(u => u.Role.Name == Mechanic);

    internal static IQueryable<RepairRequest> Visible(FleetDbContext db, UserSession session)
    {
        var actor = session.Current!;
        return actor.Role switch {
            Admin => db.RepairRequests,
            Dispatcher => db.RepairRequests.Where(r => r.CreatedByUserId == actor.UserId),
            Mechanic => db.RepairRequests.Where(r => r.AssignedMechanicUserId == actor.UserId),
            _ => db.RepairRequests.Where(r => false)
        };
    }

    private static bool Known(string? status) => status is "New" or "InProgress" or "Completed" or "Cancelled";
    private static IResult Conflict(string reason) => Results.Problem(statusCode: 409, title: reason);
    private static IResult Stale() => Conflict("Заявка изменена. Обновите карточку.");

    private static async Task<IResult> List(FleetDbContext db, UserSession session,
        [AsParameters] Registers.Paging p, string? status, int? vehicleId, int? assignedMechanicUserId,
        CancellationToken ct)
    {
        if (!p.Valid || (status != null && !Known(status)) || vehicleId <= 0 || assignedMechanicUserId <= 0)
            return Results.BadRequest();
        var query = Visible(db, session).AsNoTracking();
        if (status != null) query = query.Where(r => r.Status == status);
        if (vehicleId != null) query = query.Where(r => r.VehicleId == vehicleId);
        if (assignedMechanicUserId != null) query = query.Where(r => r.AssignedMechanicUserId == assignedMechanicUserId);
        var total = await query.CountAsync(ct);
        var unread = RequestChat.Unread(db,session.Current!.UserId);
        var page = await query.OrderByDescending(r => r.RequestId).Skip((p.Page - 1) * p.Size)
            .Take(p.Size).Select(r => new { Row = r, Count = unread.Count(m => m.RequestId == r.RequestId) }).ToListAsync(ct);
        var items = page.Select(x => Card.From(x.Row) with { Unread = x.Count });
        return Results.Ok(new { p.Page, p.Size, total, items });
    }

    private static async Task<IResult> Add(Create input, FleetDbContext db, UserSession session, CancellationToken ct)
    {
        var title = input.Title?.Trim();
        var description = input.Description?.Trim();
        if (input.VehicleId <= 0 || input.AssignedMechanicUserId <= 0 ||
            string.IsNullOrEmpty(title) || title.Length > 160 || title.Any(char.IsControl) ||
            string.IsNullOrEmpty(description) || description.Length > 4000 ||
            input.Priority is not ("Low" or "Normal" or "High" or "Urgent"))
            return Results.BadRequest();
        var actor = session.Current!.UserId;
        var now = DateTimeOffset.UtcNow;
        var row = new RepairRequest { VehicleId = input.VehicleId, CreatedByUserId = actor,
            Title = title, Description = description, Priority = input.Priority, CreatedAtUtc = now };
        row.RecordStatus("New", actor, now);
        if (input.AssignedMechanicUserId is int mechanic) row.Assign(mechanic, actor, now);
        db.RepairRequests.Add(row);
        return await Save(db, row, true, ct);
    }

    private static async Task<IResult> Assign(int id, Assignment input, FleetDbContext db,
        UserSession session, CancellationToken ct)
    {
        if (input.Version?.Length != 8 || input.AssignedMechanicUserId <= 0) return Results.BadRequest();
        var row = await Visible(db, session).SingleOrDefaultAsync(r => r.RequestId == id, ct);
        if (row == null) return Results.NotFound();
        if (!row.Version.SequenceEqual(input.Version)) return Stale();
        if (row.ClosedAtUtc != null || row.AssignedMechanicUserId == input.AssignedMechanicUserId ||
            (row.Status == "InProgress" && input.AssignedMechanicUserId == null))
            return Conflict("Назначение недопустимо в текущем состоянии.");
        row.Assign(input.AssignedMechanicUserId, session.Current!.UserId, DateTimeOffset.UtcNow);
        return await Save(db, row, true, ct);
    }

    private static async Task<IResult> ChangeStatus(int id, Transition input, FleetDbContext db,
        UserSession session, CancellationToken ct)
    {
        if (input.Version?.Length != 8 || !Known(input.Status)) return Results.BadRequest();
        var row = await Visible(db, session).SingleOrDefaultAsync(r => r.RequestId == id, ct);
        if (row == null) return Results.NotFound();
        var actor = session.Current!;
        if ((actor.Role == Dispatcher && (input.Status != "Cancelled" || row.Status != "New")) ||
            (actor.Role == Mechanic && input.Status == "Cancelled")) return Results.Forbid();
        if (!row.Version.SequenceEqual(input.Version)) return Stale();
        if (!RepairRules.Allows(row.Status, input.Status!, row.AssignedMechanicUserId.HasValue))
            return Conflict("Недопустимый переход статуса.");
        row.RecordStatus(input.Status!, actor.UserId, DateTimeOffset.UtcNow);
        return await Save(db, row, false, ct);
    }

    private static async Task<IResult> Save(FleetDbContext db, RepairRequest row, bool checkMechanic,
        CancellationToken ct)
    {
        var creating = row.RequestId == 0;
        // Hold the mechanic and role reads until commit. EF also checks the original rowversion on UPDATE.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        // Serialize writers before EF inserts child events, which also acquire FK locks.
        if (!creating)
        {
            var current = await db.Database.SqlQuery<int>($"""
                SELECT RequestId AS [Value] FROM dbo.RepairRequests WITH (UPDLOCK)
                WHERE RequestId = {row.RequestId} AND Version = {row.Version}
                """).AnyAsync(ct);
            if (!current) return Stale();
        }
        if (creating && !await db.Vehicles.AnyAsync(v => v.VehicleId == row.VehicleId, ct))
            return Results.NotFound();
        if (checkMechanic && row.AssignedMechanicUserId is int id &&
            !await Mechanics(db).AnyAsync(u => u.UserId == id, ct))
            return Results.Problem(statusCode: 400, title: "Механик недоступен.");
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 547 })
        { return Conflict("Связанные данные изменились."); }
        return creating ? Results.Created($"/api{Root}/{row.RequestId}", Card.From(row)) : Results.Ok(Card.From(row));
    }
}
