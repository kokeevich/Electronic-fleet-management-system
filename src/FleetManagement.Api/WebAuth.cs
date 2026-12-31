using System.Security.Claims;
using System.Threading.RateLimiting;
using FleetManagement.Models;
using FleetManagement.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

internal sealed class WebUsers(FleetDbContext db) : IUserStore
{
    public Task<User?> FindByLoginAsync(string login) =>
        db.Users.Include(u => u.Role).SingleOrDefaultAsync(u => u.Login == login);
}

internal static class WebAuth
{
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    internal sealed record Ticket(int UserId, byte[] Version, string Role);
    public sealed record Credentials(string? Login, string? Password);

    public static void AddWebAuth(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddScoped<UserSession>();
        services.AddScoped<AccessService>();
        services.AddScoped<IUserStore, WebUsers>();
        services.AddScoped<FleetManagement.Services.AuthenticationService>();
        services.AddAuthentication(Scheme).AddCookie(options =>
        {
            options.Cookie.Name = "__Host-Fleet";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
            options.ExpireTimeSpan = Lifetime;
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = Validate;
            options.Events.OnRedirectToLogin = ctx => Deny(ctx.Response, 401);
            options.Events.OnRedirectToAccessDenied = ctx => Deny(ctx.Response, 403);
        });
        services.AddAuthorization(options =>
        {
            foreach (var permission in Enum.GetValues<Permission>())
                options.AddPolicy(permission.ToString(), policy => policy.RequireAuthenticatedUser()
                    .RequireAssertion(ctx => ctx.Resource is HttpContext http &&
                        http.RequestServices.GetRequiredService<AccessService>().Can(permission)));
        });
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-Token";
            options.Cookie.Name = "__Host-Fleet-CSRF";
            options.Cookie.Path = "/";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.HttpOnly = true;
        });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy("messages", http => RateLimitPartition.GetFixedWindowLimiter(
                http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
            options.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 8, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    private static Task Deny(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }

    private static async Task Validate(CookieValidatePrincipalContext ctx)
    {
        var services = ctx.HttpContext.RequestServices;
        var cache = services.GetRequiredService<IMemoryCache>();
        var key = ctx.Principal?.FindFirstValue(ClaimTypes.Sid);
        if (key != null && cache.TryGetValue<Ticket>(key, out var ticket) && ticket != null)
        {
            var db = services.GetRequiredService<FleetDbContext>();
            var current = await db.Users.Where(u => u.UserId == ticket.UserId)
                .Select(u => new { Version = EF.Property<byte[]>(u, "AccessVersion"), u.Role.Name })
                .SingleOrDefaultAsync(ctx.HttpContext.RequestAborted);
            if (current != null && current.Name == ticket.Role && current.Version.SequenceEqual(ticket.Version))
            {
                services.GetRequiredService<UserSession>().SignIn(new SessionUser(
                    ticket.UserId, ctx.Principal!.Identity!.Name!, ticket.Role));
                return;
            }
            cache.Remove(key);
        }
        ctx.RejectPrincipal();
        await ctx.HttpContext.SignOutAsync(Scheme);
    }

    public static void MapAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");
        auth.MapGet("/csrf", (HttpContext http, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(http).RequestToken }));
        auth.MapPost("/login", Login).RequireRateLimiting("login");
        auth.MapGet("/me", (UserSession session) => Results.Ok(session.Current)).RequireAuthorization();
        auth.MapPost("/logout", async (HttpContext http, IMemoryCache cache) =>
        {
            cache.Remove(http.User.FindFirstValue(ClaimTypes.Sid)!);
            await http.SignOutAsync(Scheme);
            return Results.NoContent();
        }).RequireAuthorization();
    }

    private static async Task<IResult> Login(Credentials input, HttpContext http,
        FleetManagement.Services.AuthenticationService auth, UserSession session,
        FleetDbContext db, IMemoryCache cache)
    {
        if (string.IsNullOrWhiteSpace(input.Login) || input.Login.Length > 100 ||
            string.IsNullOrEmpty(input.Password) || input.Password.Length > 1024)
            return Results.BadRequest();
        if (http.User.Identity?.IsAuthenticated == true) return Results.Conflict();
        if (!await auth.SignInAsync(input.Login, input.Password)) return Results.Unauthorized();
        var user = session.Current!;
        var version = db.Entry(db.Users.Local.Single(u => u.UserId == user.UserId))
            .Property<byte[]>("AccessVersion").CurrentValue;
        var key = Guid.NewGuid().ToString("N");
        cache.Set(key, new Ticket(user.UserId, version, user.Role), Lifetime);
        var identity = new ClaimsIdentity(new[] {
            new Claim(ClaimTypes.Sid, key),
            new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
            new Claim(ClaimTypes.Name, user.FullName),
            new Claim(ClaimTypes.Role, user.Role)
        }, Scheme);
        await http.SignInAsync(Scheme, new ClaimsPrincipal(identity));
        return Results.Ok(user);
    }
}
