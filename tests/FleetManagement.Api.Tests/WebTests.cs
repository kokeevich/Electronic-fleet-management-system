using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FleetManagement.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

public sealed class SqlFactAttribute : FactAttribute
{
    public SqlFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("FLEET_SQL_TESTS") != "1")
            Skip = "Requires FleetP1Tests on LocalDB.";
    }
}

public sealed partial class WebTests : IDisposable
{
    private static readonly string Connection = TestConnection();

    private static string TestConnection()
    {
        var name = Environment.GetEnvironmentVariable("FLEET_CI_DATABASE");
        if (string.IsNullOrEmpty(name))
            return @"Server=(localdb)\FleetPortfolio;Database=FleetP1Tests;Integrated Security=True;TrustServerCertificate=True";
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"\AFleetCi_[0-9a-f]{32}\z"))
            throw new InvalidOperationException("Invalid CI database");
        return $@"Server=(localdb)\FleetChecks;Database={name};Integrated Security=True;TrustServerCertificate=True";
    }
    private readonly WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>()
        .WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:Fleet", Connection));
    private readonly string login = "test-" + Guid.NewGuid().ToString("N");
    private readonly string password = Guid.NewGuid().ToString("N");
    private HttpClient Client() => factory.CreateClient(new() {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    private async Task Change(string sql, string? role = null)
    {
        await using var db = new SqlConnection(Connection);
        await db.OpenAsync();
        await using var cmd = new SqlCommand(sql, db);
        cmd.Parameters.AddWithValue("@login", login);
        if (role != null) cmd.Parameters.AddWithValue("@role", role);
        if (sql.Contains("@hash")) cmd.Parameters.AddWithValue("@hash", PasswordHasher.Hash(password));
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task Account(string role, Func<HttpClient, Task> test)
    {
        await Change(@"INSERT dbo.Users(RoleId,LastName,FirstName,Login,Password)
            SELECT RoleId,N'Тест',N'API',@login,@hash FROM Roles WHERE Name=@role", role);
        try
        {
            using var client = Client();
            await Csrf(client);
            await test(client);
        }
        finally { await Change("DELETE dbo.Users WHERE Login=@login"); }
    }

    private static async Task Csrf(HttpClient client)
    {
        var json = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        client.DefaultRequestHeaders.Remove("X-CSRF-Token");
        client.DefaultRequestHeaders.Add("X-CSRF-Token", json.GetProperty("token").GetString());
    }

    private Task<HttpResponseMessage> Login(HttpClient client) =>
        client.PostAsJsonAsync("/api/auth/login", new { login, password });

    [Fact]
    public async Task AnonymousAndMissingCsrf()
    {
        using var c = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Login(c)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("http://localhost/api/auth/csrf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/internal/vehicles")).StatusCode);
    }

    [Fact]
    public async Task RateLimit()
    {
        using var c = Client();
        await Csrf(c);
        for (int i = 0; i < 8; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/login", new {})).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(c)).StatusCode);
    }

    [SqlFact]
    public Task DispatcherSession() => Account("Диспетчер", async c =>
    {
        var wrong = await c.PostAsJsonAsync("/api/auth/login", new { login, password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        var response = await Login(c);
        response.EnsureSuccessStatusCode();
        var cookie = response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("__Host-Fleet="));
        foreach (var flag in new[] { "httponly", "secure", "samesite=strict" })
            Assert.Contains(flag, cookie.ToLowerInvariant());
        var me = await c.GetStringAsync("/api/auth/me");
        Assert.DoesNotContain("password", me.ToLowerInvariant());
        Assert.DoesNotContain("PBKDF2", me);
        Assert.Equal("Диспетчер", JsonDocument.Parse(me).RootElement.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync("/api/auth/logout", null)).StatusCode);
        await Csrf(c);
        Assert.Equal(HttpStatusCode.Conflict, (await Login(c)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync("/api/auth/logout", null)).StatusCode);
        using var replay = Client();
        replay.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replay.GetAsync("/api/auth/me")).StatusCode);
    });

    [SqlFact]
    public Task Registers() => Account("Механик", async c =>
    {
        (await Login(c)).EnsureSuccessStatusCode();
        foreach (var route in new[] { "drivers", "assignments", "documents", "maintenance", "vehicles" })
        {
            var data = await c.GetFromJsonAsync<JsonElement>("/api/" + route + "?size=2");
            Assert.Equal(2, data.GetProperty("items").GetArrayLength());
        }
        var result = await c.GetFromJsonAsync<JsonElement>("/api/vehicles?search=Solaris&brand=Hyundai");
        Assert.True(result.GetProperty("total").GetInt32() > 0);
        foreach (var route in new[] { "vehicles/1", "vehicles/1/history", "notifications" })
            (await c.GetAsync("/api/" + route)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/vehicles/2147483647")).StatusCode);
        foreach (var route in new[] { "vehicles?page=0", "vehicles?size=101", "documents?driverId=-1" })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/" + route)).StatusCode);
    });

    [SqlFact]
    public Task ObserverAndRoleChange() => Account("Наблюдатель", async c =>
    {
        (await Login(c)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/notifications")).StatusCode);
        (await c.GetAsync("/api/vehicles")).EnsureSuccessStatusCode();
        await Change("UPDATE Users SET RoleId=(SELECT RoleId FROM Roles WHERE Name=@role) WHERE Login=@login", "Механик");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/vehicles")).StatusCode);
    });

    [SqlFact]
    public Task BlockAndDelete() => Account("Администратор", async c =>
    {
        (await Login(c)).EnsureSuccessStatusCode();
        (await c.GetAsync("/api/notifications")).EnsureSuccessStatusCode();
        await Change("UPDATE Users SET IsBlocked=1 WHERE Login=@login");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        await Csrf(c);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(c)).StatusCode);
        await Change("UPDATE Users SET IsBlocked=0 WHERE Login=@login");
        (await Login(c)).EnsureSuccessStatusCode();
        await Change("DELETE Users WHERE Login=@login");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
    });

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [SqlFact]
    public Task Expiry() => Account("Диспетчер", async _ =>
    {
        var clock = new Clock();
        using var timed = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
            services.PostConfigureAll<CookieAuthenticationOptions>(o => o.TimeProvider = clock)));
        using var c = timed.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await Csrf(c);
        (await Login(c)).EnsureSuccessStatusCode();
        clock.Now = clock.Now.AddMinutes(29);
        (await c.GetAsync("/api/auth/me")).EnsureSuccessStatusCode();
        clock.Now = clock.Now.AddMinutes(2);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
    });

    [SqlFact]
    public Task PasswordChange() => Account("Диспетчер", async c =>
    {
        (await Login(c)).EnsureSuccessStatusCode();
        await Change("UPDATE Users SET Password=@hash WHERE Login=@login");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
    });

    public void Dispose() => factory.Dispose();
}
