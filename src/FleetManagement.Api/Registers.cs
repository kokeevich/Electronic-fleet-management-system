using FleetManagement.Models;
using FleetManagement.Services;
using Microsoft.EntityFrameworkCore;

internal static class Registers
{
    public record Paging(int Page = 1, int Size = 20)
    {
        public bool Valid => Page is >= 1 and <= 100000 && Size is >= 1 and <= 100;
    }

    private static async Task<IResult> ListPage<T>(IQueryable<T> query, Paging p, CancellationToken ct)
    {
        if (!p.Valid) return Results.BadRequest();
        var total = await query.CountAsync(ct);
        var items = await query.Skip((p.Page - 1) * p.Size).Take(p.Size).ToListAsync(ct);
        return Results.Ok(new { p.Page, p.Size, total, items });
    }

    public static void MapRegisters(this RouteGroupBuilder api)
    {
        var cars = api.MapGroup("/vehicles").RequireAuthorization(nameof(Permission.ViewVehicles));
        cars.MapGet("", Vehicles);
        cars.MapGet("/{id:int}", async (int id, FleetDbContext db, CancellationToken ct) =>
        {
            if (id <= 0) return Results.BadRequest();
            var vehicle = await db.Vehicles.AsNoTracking().SingleOrDefaultAsync(v => v.VehicleId == id, ct);
            return vehicle == null ? Results.NotFound() : Results.Ok(VehicleData.From(vehicle));
        });
        cars.MapGet("/{id:int}/history", History).RequireAuthorization(
            nameof(Permission.ViewDrivers), nameof(Permission.ViewDocuments), nameof(Permission.ViewMaintenance));

        api.MapGet("/drivers", (FleetDbContext db, [AsParameters] Paging p, CancellationToken ct) =>
            ListPage(db.Drivers.OrderBy(d => d.DriverId).Select(d => new {
                d.DriverId, d.LastName, d.FirstName, d.MiddleName, d.Phone,
                d.LicenseNumber, d.LicenseCategory, d.LicenseIssueDate, d.LicenseExpiryDate
            }), p, ct)).RequireAuthorization(nameof(Permission.ViewDrivers));

        api.MapGet("/assignments", (FleetDbContext db, [AsParameters] Paging p, int? vehicleId,
            int? driverId, CancellationToken ct) =>
            vehicleId <= 0 || driverId <= 0 ? Task.FromResult(Results.BadRequest()) :
                ListPage(Assignments(db, vehicleId, driverId), p, ct))
            .RequireAuthorization(nameof(Permission.ViewDrivers), nameof(Permission.ViewVehicles));
        api.MapGet("/documents", (FleetDbContext db, [AsParameters] Paging p, int? vehicleId,
            int? driverId, CancellationToken ct) =>
            vehicleId <= 0 || driverId <= 0 ? Task.FromResult(Results.BadRequest()) :
                ListPage(Documents(db, vehicleId, driverId), p, ct))
            .RequireAuthorization(nameof(Permission.ViewDocuments));
        api.MapGet("/maintenance", (FleetDbContext db, [AsParameters] Paging p, int? vehicleId,
            CancellationToken ct) => vehicleId <= 0 ? Task.FromResult(Results.BadRequest()) :
                ListPage(Works(db, vehicleId), p, ct))
            .RequireAuthorization(nameof(Permission.ViewMaintenance));
        api.MapGet("/notifications", async (AccessService access, UserSession session,
            DbContextOptions<FleetDbContext> options) =>
        {
            var service = new NotificationService(access, session, () => new FleetDbContext(options));
            try { return Results.Ok(await service.LoadAsync()); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        }).RequireAuthorization(nameof(Permission.ViewNotifications));
    }

    private static async Task<IResult> Vehicles(FleetDbContext db, [AsParameters] Paging p,
        string? search, string? status, string? brand, int? year, CancellationToken ct)
    {
        if (search?.Length > 100 || status?.Length > 50 || brand?.Length > 100 ||
            year < 1900 || year > DateTime.Today.Year + 1) return Results.BadRequest();
        var query = db.Vehicles.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(v => v.Brand.Contains(term) || v.Model.Contains(term)
                || v.LicensePlate.Contains(term) || (v.VinNumber != null && v.VinNumber.Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(v => v.Status == status.Trim());
        if (!string.IsNullOrWhiteSpace(brand)) query = query.Where(v => v.Brand == brand.Trim());
        if (year.HasValue) query = query.Where(v => v.YearOfManufacture == year);
        return await ListPage(query.OrderBy(v => v.VehicleId).Select(v => VehicleData.From(v)), p, ct);
    }

    private record Assignment(int AssignmentId, int VehicleId, int DriverId, string LastName,
        string FirstName, DateOnly StartDate, DateOnly? EndDate);
    private record Paper(int DocumentId, int? VehicleId, int? DriverId, string DocumentType,
        string DocumentNumber, DateOnly IssueDate, DateOnly? ExpiryDate, string? IssuingOrganization, decimal? Cost);
    private record Work(int WorkId, int VehicleId, DateOnly WorkDate, string WorkType, int Mileage,
        decimal Cost, string? Description, DateOnly? NextMaintenanceDate, int? NextMaintenanceMileage);

    private static IQueryable<Assignment> Assignments(FleetDbContext db, int? vehicle, int? driver) =>
        db.VehicleAssignments.Where(a => (!vehicle.HasValue || a.VehicleId == vehicle)
            && (!driver.HasValue || a.DriverId == driver))
            .OrderByDescending(a => a.StartDate).ThenByDescending(a => a.AssignmentId)
            .Select(a => new Assignment(a.AssignmentId, a.VehicleId, a.DriverId,
                a.Driver.LastName, a.Driver.FirstName, a.StartDate, a.EndDate));

    private static IQueryable<Paper> Documents(FleetDbContext db, int? vehicle, int? driver) =>
        db.Documents.Where(d => (!vehicle.HasValue || d.VehicleId == vehicle)
            && (!driver.HasValue || d.DriverId == driver))
            .OrderByDescending(d => d.IssueDate).ThenByDescending(d => d.DocumentId)
            .Select(d => new Paper(d.DocumentId, d.VehicleId, d.DriverId, d.DocumentType,
                d.DocumentNumber, d.IssueDate, d.ExpiryDate, d.IssuingOrganization, d.Cost));

    private static IQueryable<Work> Works(FleetDbContext db, int? vehicle) =>
        db.MaintenanceRepairs.Where(w => !vehicle.HasValue || w.VehicleId == vehicle)
            .OrderByDescending(w => w.WorkDate).ThenByDescending(w => w.WorkId)
            .Select(w => new Work(w.WorkId, w.VehicleId, w.WorkDate, w.WorkType, w.Mileage,
                w.Cost, w.Description, w.NextMaintenanceDate, w.NextMaintenanceMileage));

    private static async Task<IResult> History(int id, FleetDbContext db, CancellationToken ct)
    {
        if (id <= 0) return Results.BadRequest();
        if (!await db.Vehicles.AnyAsync(v => v.VehicleId == id, ct)) return Results.NotFound();
        return Results.Ok(new {
            vehicleId = id,
            assignments = await Assignments(db, id, null).ToListAsync(ct),
            documents = await Documents(db, id, null).ToListAsync(ct),
            maintenance = await Works(db, id).ToListAsync(ct)
        });
    }
}
