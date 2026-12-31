using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FleetManagement.Models;
using FleetManagement.Services;
using Microsoft.Data.SqlClient;
using Xunit;

public sealed partial class WebTests
{
    private const string Root = "/api/repair-requests";
    private record Actor(HttpClient Client, int Id);
    private record Row(int RequestId, int CreatedByUserId, int? AssignedMechanicUserId,
        string Status, string Version, DateTimeOffset? ClosedAtUtc)
    {
        public string Url => $"{Root}/{RequestId}";
    }

    private async Task Scenario(string[] roles, Func<Actor[], Task> run)
    {
        var actors = new List<Actor>();
        var hash = PasswordHasher.Hash(password);
        await using var db = new SqlConnection(Connection);
        await db.OpenAsync();
        try
        {
            foreach (var role in roles)
            {
                var name = login + "-" + actors.Count;
                await using var cmd = new SqlCommand(@"INSERT Users(RoleId,LastName,FirstName,Login,Password)
                    OUTPUT inserted.UserId SELECT RoleId,N'Тест',N'Заявка',@name,@hash FROM Roles WHERE Name=@role", db);
                cmd.Parameters.AddWithValue("@name", name);
                cmd.Parameters.AddWithValue("@hash", hash);
                cmd.Parameters.AddWithValue("@role", role);
                var actor = new Actor(Client(), (int)(await cmd.ExecuteScalarAsync())!);
                actors.Add(actor);
                await Csrf(actor.Client);
                (await actor.Client.PostAsJsonAsync("/api/auth/login", new { login = name, password })).EnsureSuccessStatusCode();
                await Csrf(actor.Client);
            }
            await run(actors.ToArray());
        }
        finally
        {
            foreach (var actor in actors) actor.Client.Dispose();
            await Change(@"DECLARE @ids TABLE (id int);
                INSERT @ids SELECT RequestId FROM RepairRequests WHERE CreatedByUserId IN
                    (SELECT UserId FROM Users WHERE Login LIKE @login+'-%');
                DELETE RepairRequestMessageReads WHERE RequestId IN (SELECT id FROM @ids);
                DELETE RepairRequestMessages WHERE RequestId IN (SELECT id FROM @ids);
                DELETE RepairRequestStatusHistory WHERE RequestId IN (SELECT id FROM @ids);
                DELETE RepairRequestAssignments WHERE RequestId IN (SELECT id FROM @ids);
                DELETE RepairRequests WHERE RequestId IN (SELECT id FROM @ids);
                DELETE DirectMessages WHERE SenderUserId IN (SELECT UserId FROM Users WHERE Login LIKE @login+'-%');
                DELETE Users WHERE Login LIKE @login+'-%';");
        }
    }

    private static async Task<Row> Read(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Row>())!;
    }

    private static async Task<Row> New(Actor creator, int? mechanic = null)
    {
        var result = await creator.Client.PostAsJsonAsync(Root, new { vehicleId = 1, title = "Тормоза",
            description = "Проверить колодки", assignedMechanicUserId = mechanic, priority = "High",
            createdByUserId = -1, status = "Completed" });
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        var row = await Read(result);
        Assert.Equal(creator.Id, row.CreatedByUserId);
        Assert.Equal("New", row.Status);
        return row;
    }

    private static Task<HttpResponseMessage> Status(Actor user, Row row, string status) =>
        user.Client.PatchAsJsonAsync(row.Url + "/status", new { status, row.Version });
    private static Task<HttpResponseMessage> Assign(Actor user, Row row, int? id) =>
        user.Client.PatchAsJsonAsync(row.Url + "/assignment", new { assignedMechanicUserId = id, row.Version });

    private static async Task<string> Stock()
    {
        await using var db = new SqlConnection(Connection);
        await db.OpenAsync();
        await using var cmd = new SqlCommand(@"SELECT CONCAT(
            (SELECT COUNT(*) FROM MaintenanceRepairs),':',(SELECT SUM(Cost) FROM MaintenanceRepairs),
            ':',(SELECT SUM(Quantity) FROM Parts),':',(SELECT COUNT(*) FROM WorkParts))", db);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    [SqlFact]
    public Task RepairFlow() => Scenario(["Диспетчер","Механик","Механик","Администратор","Диспетчер","Наблюдатель"], async a =>
    {
        var before = await Stock();
        var row = await New(a[0]);
        Assert.Equal(HttpStatusCode.Conflict, (await Status(a[3], row, "InProgress")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Assign(a[0], row, a[0].Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a[5].Client.GetAsync(Root)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a[4].Client.GetAsync(row.Url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Assign(a[4], row, a[1].Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a[1].Client.GetAsync(Root + "/mechanics")).StatusCode);
        var mechanics = await a[0].Client.GetFromJsonAsync<JsonElement[]>(Root + "/mechanics");
        Assert.Contains(mechanics!, m => m.GetProperty("userId").GetInt32() == a[1].Id);
        row = await Read(await Assign(a[0], row, a[1].Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await Status(a[0], row, "InProgress")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Status(a[1], row, "Completed")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Status(a[1], row, "Cancelled")).StatusCode);
        row = await Read(await Status(a[1], row, "InProgress"));
        Assert.Equal(HttpStatusCode.Conflict, (await Assign(a[0], row, null)).StatusCode);
        row = await Read(await Assign(a[0], row, a[2].Id));
        var filter = $"{Root}?vehicleId=1&status=InProgress&assignedMechanicUserId={a[2].Id}";
        var list = await a[2].Client.GetFromJsonAsync<JsonElement>(filter);
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        var hidden = await a[1].Client.GetFromJsonAsync<JsonElement>(filter);
        Assert.Equal(0, hidden.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await a[1].Client.GetAsync(row.Url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a[1].Client.GetAsync(row.Url + "/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Status(a[1], row, "Completed")).StatusCode);
        row = await Read(await Status(a[2], row, "Completed"));
        Assert.NotNull(row.ClosedAtUtc);
        Assert.Equal(HttpStatusCode.Conflict, (await Assign(a[3], row, a[1].Id)).StatusCode);
        var history = await a[0].Client.GetFromJsonAsync<JsonElement[]>(row.Url + "/history");
        Assert.Equal(new[] { "New","InProgress","Completed" }, history!.Select(x => x.GetProperty("newStatus").GetString()));
        Assert.Equal(a[2].Id, history![2].GetProperty("changedByUserId").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await a[0].Client.GetAsync(row.Url + "/audit")).StatusCode);
        var audit = await a[3].Client.GetFromJsonAsync<JsonElement>(row.Url + "/audit");
        Assert.Equal(2, audit.GetProperty("assignments").GetArrayLength());
        Assert.Equal(before, await Stock());
    });

    [SqlFact]
    public Task RepairRace() => Scenario(["Диспетчер","Механик","Администратор"], async a =>
    {
        var row = await New(a[0], a[1].Id);
        var responses = await Task.WhenAll(Status(a[1], row, "InProgress"), Status(a[2], row, "Cancelled"));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        var winner = await Read(responses.Single(r => r.IsSuccessStatusCode));
        Assert.NotEqual(row.Version, winner.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await Assign(a[0], row, null)).StatusCode);
        var history = await a[0].Client.GetFromJsonAsync<JsonElement[]>(row.Url + "/history");
        Assert.Equal(2, history!.Length);
        Assert.Equal(winner.Status, history[1].GetProperty("newStatus").GetString());
    });

    [SqlFact]
    public Task RepairCancellation() => Scenario(["Диспетчер","Механик"], async a =>
    {
        var c = a[0].Client;
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(Root,
            new { vehicleId = 1, title = " ", description = "x" })).StatusCode);
        await Change("UPDATE Users SET IsBlocked=1 WHERE Login=@login+'-1'");
        var row = await New(a[0]);
        Assert.Equal(HttpStatusCode.BadRequest, (await Assign(a[0], row, a[1].Id)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync(row.Url + "/assignment", new { row.Version })).StatusCode);
        var closed = await Read(await Status(a[0], row, "Cancelled"));
        Assert.NotNull(closed.ClosedAtUtc);
        c.DefaultRequestHeaders.Remove("X-CSRF-Token");
        Assert.Equal(HttpStatusCode.BadRequest, (await Status(a[0], closed, "Cancelled")).StatusCode);
    });

    [Fact]
    public void RepairTransitions()
    {
        string[] states = ["New","InProgress","Completed","Cancelled"];
        foreach (var from in states)
        foreach (var to in states)
        {
            var cancel = (from == "New" || from == "InProgress") && to == "Cancelled";
            Assert.Equal(cancel, RepairRules.Allows(from, to, false));
            Assert.Equal(cancel || (from == "New" && to == "InProgress") ||
                (from == "InProgress" && to == "Completed"), RepairRules.Allows(from, to, true));
        }
    }
}
