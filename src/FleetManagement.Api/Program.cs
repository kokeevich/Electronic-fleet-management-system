using System.Net;
using FleetManagement.Models;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Fleet");
builder.Services.AddRazorPages();
if (builder.Environment.IsDevelopment() && builder.Configuration["Fleet:LocalCertificate"] is { Length: > 0 } thumbprint)
{
    using var store = new System.Security.Cryptography.X509Certificates.X509Store(
        System.Security.Cryptography.X509Certificates.StoreName.My,
        System.Security.Cryptography.X509Certificates.StoreLocation.CurrentUser);
    store.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadOnly);
    var certificate = store.Certificates.Find(
        System.Security.Cryptography.X509Certificates.X509FindType.FindByThumbprint, thumbprint, true).Single();
    builder.WebHost.ConfigureKestrel(server => server.ConfigureHttpsDefaults(https => https.ServerCertificate = certificate));
}
builder.Services.AddWebAuth();
builder.Services.AddSignalR();
builder.Services.AddSingleton<Connections>();
builder.Services.AddScoped<RequestEvents>();
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Services.AddScoped(sp => new FleetManagement.Services.CatalogEditService(
    sp.GetRequiredService<FleetManagement.Services.AccessService>(),
    sp.GetRequiredService<FleetManagement.Services.UserSession>(),
    () => new FleetDbContext(sp.GetRequiredService<DbContextOptions<FleetDbContext>>())));
builder.Services.AddProblemDetails();
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
if (string.IsNullOrWhiteSpace(connection))
    builder.Services.AddDbContext<FleetDbContext>();
else
    builder.Services.AddDbContext<FleetDbContext>(options => options.UseSqlServer(connection));

var app = builder.Build();
app.UseExceptionHandler(error => error.Run(context =>
    Results.Problem(statusCode: 503, title: "Service unavailable").ExecuteAsync(context)));

app.Use(async (http, next) =>
{
    // Demo accounts are public. Reject network clients even on a wildcard binding.
    var peer = http.Connection.RemoteIpAddress;
    var host = http.Request.Host.Host;
    if ((peer != null && !IPAddress.IsLoopback(peer)) ||
        !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host is "127.0.0.1" or "[::1]"))
    {
        http.Response.StatusCode = 404;
        return;
    }
    var headers = http.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["X-Frame-Options"] = "SAMEORIGIN";
    headers.ContentSecurityPolicy = "default-src 'self'; base-uri 'none'; object-src 'none'; " +
        "frame-ancestors 'self'; form-action 'self'; connect-src 'self' wss://" + http.Request.Host + ";";
    if (!http.Request.IsHttps && !http.Request.Path.StartsWithSegments("/internal") &&
        !http.Request.Path.StartsWithSegments("/hubs"))
    {
        http.Response.StatusCode = 400;
        return;
    }
    await next();
});
app.UseStatusCodePages();
app.UseStaticFiles();
app.UseRouting();

app.Use(async (http, next) =>
{
    if (http.Request.Path.StartsWithSegments("/hubs") &&
        (!http.Request.IsHttps || http.Request.Headers.Origin.ToString() != $"{http.Request.Scheme}://{http.Request.Host}"))
    {
        http.Response.StatusCode = 403;
        return;
    }
    if (http.Request.Path.StartsWithSegments("/api"))
    {
        http.Response.Headers.CacheControl = "no-store";
        if (string.IsNullOrWhiteSpace(connection))
        {
            http.Response.StatusCode = 503;
            return;
        }
    }
    await next();
});
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.Use(async (http, next) =>
{
    if (http.Request.Path.StartsWithSegments("/api") &&
        !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) &&
        !HttpMethods.IsOptions(http.Request.Method))
    {
        var csrf = http.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>();
        if (!await csrf.IsRequestValidAsync(http))
        {
            http.Response.StatusCode = 400;
            return;
        }
    }
    await next();
});
app.MapRazorPages();
app.MapHub<RequestHub>("/hubs/requests", options => {
    options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
    options.CloseOnAuthenticationExpiration = true;
}).RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute {
    Roles = "Администратор,Диспетчер,Механик" });
var api = app.MapGroup("/api");
api.MapAuth();
api.MapRegisters();
api.MapCabinets();
api.MapRepairs();
api.MapDirect();

var local = app.MapGroup("/internal");
local.AddEndpointFilter(async (context, next) =>
{
    var http = context.HttpContext;
    var ip = http.Connection.RemoteIpAddress;
    if (ip is null || !IPAddress.IsLoopback(ip) ||
        !new[] { "localhost", "127.0.0.1", "[::1]" }.Contains(http.Request.Host.Host))
        return Results.NotFound();

    http.Response.Headers.CacheControl = "no-store";
    return await next(context);
});
local.MapGet("/live", () => Results.Ok(new { status = "ok" }));
local.MapGet("/ready", async (HttpContext http, CancellationToken token) =>
{
    var db = http.RequestServices.GetService<FleetDbContext>();
    if (db is null || string.IsNullOrWhiteSpace(connection)) return Results.StatusCode(503);
    await db.Vehicles.AnyAsync(token);
    await db.RepairRequests.AnyAsync(token);
    await db.Messages.AnyAsync(token);
    await db.DirectMessages.AnyAsync(token);
    await db.Reads.AnyAsync(token);
    await db.Set<StatusChange>().AnyAsync(token);
    await db.Set<MechanicChange>().AnyAsync(token);
    await db.Users.Select(u => EF.Property<byte[]>(u, "AccessVersion")).Take(1).ToListAsync(token);
    return Results.Ok(new { status = "ready" });
});

app.Run();

public partial class Program { }
