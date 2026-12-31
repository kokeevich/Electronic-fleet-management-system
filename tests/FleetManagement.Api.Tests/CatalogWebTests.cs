using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class WebTests
{
    private const string Catalog = "/api/catalog/";

    [SqlFact]
    public Task CatalogObserver() => Account("Наблюдатель", async c =>
    {
        (await Login(c)).EnsureSuccessStatusCode();
        await Csrf(c);
        foreach (var name in new[] {"Drivers","Assignments","Documents","Maintenance","Parts","WorkParts","AuditLog"})
        {
            var list = await c.GetFromJsonAsync<JsonElement>(Catalog + name + "?size=2");
            Assert.False(list.GetProperty("canEdit").GetBoolean());
            Assert.True(list.GetProperty("items").GetArrayLength() <= 2);
        }
        foreach (var path in new[] {"Users","Users/access","Roles","reports/fleet","reports/costs","Parts/0","Vehicles/1"})
            Assert.Equal(HttpStatusCode.Forbidden,(await c.GetAsync(Catalog+path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await c.PostAsJsonAsync(Catalog+"Parts/0",new {})).StatusCode);
    });

    [SqlFact]
    public Task CatalogMechanic() => Account("Механик", async c =>
    {
        (await Login(c)).EnsureSuccessStatusCode();
        await Csrf(c);
        Assert.Equal(HttpStatusCode.Forbidden,(await c.GetAsync(Catalog+"Drivers/0")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await c.GetAsync(Catalog+"reports/fleet")).StatusCode);
        var csv = await c.GetAsync(Catalog+"reports/costs?from=2020-01-01&to=2030-01-01&csv=true");
        Assert.Equal("text/csv",csv.Content.Headers.ContentType?.MediaType);
        var values = new Dictionary<string,string> { ["Name"]=login,["ArticleNumber"]=login,
            ["Quantity"]="2",["Cost"]="75",["Category"]="Тест" };
        try
        {
            (await c.PostAsJsonAsync(Catalog+"Parts/0",new {values})).EnsureSuccessStatusCode();
            var list = await c.GetFromJsonAsync<JsonElement>(Catalog+"Parts?search="+login);
            var path = Catalog+"Parts/"+list.GetProperty("items")[0].GetProperty("id").GetInt32();
            var original = await c.GetFromJsonAsync<JsonElement>(path);
            var version = original.GetProperty("version").GetString();
            values["Quantity"]="3";
            (await c.PostAsJsonAsync(path,new {values,version})).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Conflict,(await c.PostAsJsonAsync(path,new {values,version})).StatusCode);
            var audit = await c.GetFromJsonAsync<JsonElement>(Catalog+"AuditLog");
            Assert.Equal(2,audit.GetProperty("total").GetInt32());
            var updated = await c.GetFromJsonAsync<JsonElement>(path);
            using var delete = new HttpRequestMessage(HttpMethod.Delete,path) {
                Content = JsonContent.Create(new {version=updated.GetProperty("version")}) };
            (await c.SendAsync(delete)).EnsureSuccessStatusCode();
        }
        finally
        {
            await Change("DELETE Parts WHERE ArticleNumber=@login; DELETE AuditLog WHERE ActorUserId=(SELECT UserId FROM Users WHERE Login=@login)");
        }
    });

    [SqlFact]
    public Task CatalogAdministration() => Account("Администратор", async c =>
    {
        (await Login(c)).EnsureSuccessStatusCode();
        await Csrf(c);
        var path = Catalog+"Users";
        var form = await c.GetFromJsonAsync<JsonElement>(path+"/0");
        var roles = form.GetProperty("fields").EnumerateArray().Single(x=>x.GetProperty("key").GetString()=="RoleId")
            .GetProperty("options").EnumerateArray().ToArray();
        string Role(string label) => roles.Single(x=>x.GetProperty("label").GetString()==label).GetProperty("value").GetString()!;
        var secret = "Aa1!"+Guid.NewGuid().ToString("N");
        var values = new Dictionary<string,string> {
            ["LastName"]="Тест",["FirstName"]="Кабинет",["MiddleName"]="",["RoleId"]=Role("Механик"),
            ["Login"]=login+"-new",["Password"]=secret,["PasswordConfirmation"]=secret };
        try
        {
            (await c.PostAsJsonAsync(path+"/0",new {values})).EnsureSuccessStatusCode();
            var list = await c.GetFromJsonAsync<JsonElement>(path+"?search="+login+"-new");
            var id = list.GetProperty("items")[0].GetProperty("id").GetInt32();
            var record = await c.GetFromJsonAsync<JsonElement>(path+"/"+id);
            Assert.DoesNotContain("PBKDF2",record.GetRawText());
            values["RoleId"]=Role("Диспетчер");
            values.Remove("Password");
            values.Remove("PasswordConfirmation");
            (await c.PostAsJsonAsync(path+"/"+id,new {values,version=record.GetProperty("version")})).EnsureSuccessStatusCode();
            foreach(var blocked in new[]{true,false})
            {
                var users = await c.GetFromJsonAsync<JsonElement[]>(path+"/access");
                var version = users!.Single(u=>u.GetProperty("userId").GetInt32()==id).GetProperty("version");
                (await c.PatchAsJsonAsync(path+"/"+id+"/access",new {version,blocked})).EnsureSuccessStatusCode();
            }
            var audit = await c.GetStringAsync(Catalog+"AuditLog?search="+login);
            Assert.DoesNotContain(secret,audit);
            Assert.DoesNotContain("PBKDF2",audit);
        }
        finally
        {
            await Change("DELETE AuditLog WHERE ActorUserId=(SELECT UserId FROM Users WHERE Login=@login); DELETE Users WHERE Login=@login+'-new'");
        }
    });
}
