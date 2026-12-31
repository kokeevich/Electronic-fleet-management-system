using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using FleetManagement.Models;
using FleetManagement.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

internal static class Cabinets
{
    public sealed record Change(string? Version, Dictionary<string,string>? Values);
    public sealed record Reset(string? Password, string? Confirmation);
    public sealed record Block(bool Blocked, byte[] Version);
    private static string Stamp(object data) =>
        Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));
    private static IResult Error(string message, int status = 400) =>
        Results.Json(new { message }, statusCode: status);
    private static IResult Result(bool success, string message) => success
        ? Results.Ok(new { message }) : Error(message, message.Contains("Обновите", StringComparison.OrdinalIgnoreCase)
            || message.StartsWith("Удаление") ? 409 : 400);

    public static void MapCabinets(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/catalog").RequireAuthorization();
        group.AddEndpointFilter(async (ctx, next) =>
        {
            try { return await next(ctx); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DbUpdateConcurrencyException) { return Error("Запись изменилась. Обновите страницу.", 409); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Запись удалена"))
            { return Results.NotFound(); }
        });
        foreach (var def in CatalogDefinition.All)
        {
            var section = def.Section;
            var path = "/" + section;
            group.MapGet(path, async (AccessService access, UserSession session,
                DbContextOptions<FleetDbContext> options, [AsParameters] Registers.Paging p,
                string? search, string? badge) =>
            {
                if (!p.Valid || search?.Length > 150 || badge?.Length > 150) return Results.BadRequest();
                var service = new CatalogService(access, session, () => new FleetDbContext(options));
                var rows = await service.ReadAsync(section);
                var badges = rows.Select(r => r.Badge).Distinct().Order().ToArray();
                var query = rows.AsEnumerable();
                if (!string.IsNullOrEmpty(badge)) query = query.Where(r => r.Badge == badge);
                if (!string.IsNullOrWhiteSpace(search))
                    query = query.Where(r => $"{r.Title} {r.Subtitle} {r.Details} {r.Badge}".Contains(
                        search.Trim(), StringComparison.OrdinalIgnoreCase));
                var matches = query.ToArray();
                var items = matches.Skip((p.Page - 1) * p.Size).Take(p.Size);
                var canEdit = section != CatalogSection.AuditLog && access.Can(CatalogEditRules.PermissionFor(section));
                return Results.Ok(new { def.Title, badges, canEdit, items, p.Page, p.Size, total = matches.Length });
            }).RequireAuthorization(def.Permission.ToString());
            if (section == CatalogSection.AuditLog) continue;
            var edits = group.MapGroup(path).RequireAuthorization(CatalogEditRules.PermissionFor(section).ToString());
            edits.MapGet("/{id:int:min(0)}", async (int id, CatalogEditService editor) =>
            {
                var data = await editor.LoadAsync(section, id);
                return Results.Ok(new { data.Title, data.Fields, version = Stamp(data.Original) });
            });
            edits.MapPost("/{id:int:min(0)}", async (int id, Change change, CatalogEditService editor) =>
            {
                var data = await editor.LoadAsync(section, id);
                if (id > 0 && change.Version != Stamp(data.Original)) return Error("Запись изменилась. Обновите страницу.",409);
                if (change.Values == null || data.Fields.Any(f => !change.Values.ContainsKey(f.Key)))
                    return Results.BadRequest();
                var result = await editor.SaveAsync(data, change.Values);
                return Result(result.Success, result.Message);
            });
            if (section != CatalogSection.Roles)
                edits.MapDelete("/{id:int:min(1)}", async (int id, [FromBody] Change change, CatalogEditService editor) =>
                {
                    var data = await editor.LoadAsync(section,id);
                    if (change.Version != Stamp(data.Original)) return Error("Запись изменилась. Обновите страницу.",409);
                    var result = await editor.DeleteAsync(data);
                    return Result(result.Success, result.Message);
                });
        }

        var users = group.MapGroup("/Users").RequireAuthorization(nameof(Permission.ManageUsers));
        users.MapPost("/{id:int:min(1)}/password", async (int id, Reset reset, CatalogEditService editor) =>
        {
            var result = await editor.ResetPasswordAsync(id, reset.Password ?? "", reset.Confirmation ?? "");
            return Result(result.Success, result.Message);
        });
        users.MapGet("/access", async (FleetDbContext db) =>
            await db.Users.IgnoreQueryFilters().Select(u => new {
                u.UserId, u.Login, blocked = EF.Property<bool>(u,"IsBlocked"),
                version = EF.Property<byte[]>(u,"AccessVersion")
            }).ToListAsync());
        users.MapPatch("/{id:int:min(1)}/access", async (int id, Block input, FleetDbContext db, UserSession session) =>
        {
            var actor = session.Current!;
            if (id == actor.UserId) return Error("Нельзя заблокировать собственную запись.");
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            if (!await db.Users.AnyAsync(u => u.UserId == actor.UserId && u.Role.Name == "Администратор"))
                return Results.Forbid();
            var user = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(u => u.UserId == id);
            if (user == null) return Results.NotFound();
            var entry = db.Entry(user);
            if (input.Version?.Length != 8 || !entry.Property<byte[]>("AccessVersion").CurrentValue.SequenceEqual(input.Version))
                return Error("Обновите список пользователей.",409);
            var field = entry.Property<bool>("IsBlocked");
            if (field.CurrentValue == input.Blocked) return Results.Conflict();
            static string State(bool b) => JsonSerializer.Serialize(new { Доступ = b ? "Заблокирован" : "Разрешён" });
            db.AuditLogs.Add(AuditSnapshot.Create(actor,"Изменение","Пользователи",id,State(field.CurrentValue),State(input.Blocked)));
            field.CurrentValue = input.Blocked;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        });

        var cars = group.MapGroup("/Vehicles").RequireAuthorization(nameof(Permission.ManageVehicles));
        cars.MapGet("/{id:int:min(0)}", async (int id, FleetDbContext db) =>
        {
            var entity = id == 0 ? new Vehicle { YearOfManufacture = DateTime.Today.Year, Status = "В эксплуатации" }
                : await db.Vehicles.FindAsync(id);
            if (entity == null) return Results.NotFound();
            var data = VehicleData.From(entity);
            return Results.Ok(new { data, version = Stamp(data) });
        });
        cars.MapMethods("/{id:int:min(0)}", ["POST","DELETE"], SaveVehicle);
        group.MapGet("/reports/{kind}", Report);
    }

    private static async Task<IResult> SaveVehicle(int id, [FromBody] Change change, HttpRequest http,
        FleetDbContext db, DbContextOptions<FleetDbContext> options, UserSession session)
    {
        var store = new VehicleStore(() => new FleetDbContext(options),session);
        VehicleData? original = null;
        if (id != 0)
        {
            var entity = await db.Vehicles.FindAsync(id);
            if (entity == null) return Results.NotFound();
            original = VehicleData.From(entity);
            if (change.Version != Stamp(original)) return Error("Автомобиль изменён. Обновите страницу.",409);
        }
        VehicleResult result;
        if (HttpMethods.IsDelete(http.Method))
        {
            if (original == null) return Results.BadRequest();
            result = await store.DeleteAsync(original);
        }
        else
        {
            string Field(string key) => change.Values?.GetValueOrDefault(key) ?? "";
            if (!int.TryParse(Field("yearOfManufacture"), out var year) || !int.TryParse(Field("mileage"), out var mileage))
                return Error("Проверьте год выпуска и пробег.");
            var car = new VehicleData(id, Field("licensePlate"),Field("brand"),Field("model"),year,mileage,
                Field("status"),Field("vinNumber")).Normalize();
            if (car.Validate() is string error) return Error(error);
            result = await store.SaveAsync(original,car);
        }
        return Result(result.Success,result.Message);
    }

    private static async Task<IResult> Report(string kind, AccessService access, UserSession session,
        DbContextOptions<FleetDbContext> options, string? status, DateOnly? from, DateOnly? to,
        int vehicleId = 0, bool csv = false)
    {
        FleetDbContext Create() => new(options);
        static IResult File(string name, string content) => Results.File(
            Encoding.UTF8.GetBytes("\uFEFF"+content),"text/csv; charset=utf-8",name+".csv");
        if (kind == "fleet")
        {
            var report = await new FleetReportService(access,session,Create).GenerateAsync(status);
            return csv ? File(kind,FleetReportService.Csv(report)) : Results.Ok(report);
        }
        if (kind != "costs") return Results.NotFound();
        var service = new MaintenanceReportService(access,session,Create);
        if (!service.CanRead) return Results.Forbid();
        if (from == null || to == null || from > to || vehicleId < 0) return Error("Проверьте период отчёта.");
        try
        {
            var report = await service.GenerateAsync(from.Value,to.Value,vehicleId);
            return csv ? File(kind,MaintenanceReportService.Csv(report)) : Results.Ok(report);
        }
        catch (ArgumentException) { return Error("Проверьте автомобиль и период отчёта."); }
    }
}
