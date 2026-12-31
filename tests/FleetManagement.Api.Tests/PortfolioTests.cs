using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FleetManagement.Models;
using Microsoft.Data.SqlClient;
using Xunit;

public sealed partial class WebTests
{
    [Theory]
    [InlineData("Администратор", "InProgress", "Cancelled", true)]
    [InlineData("Диспетчер", "New", "Cancelled", true)]
    [InlineData("Диспетчер", "InProgress", "Cancelled", false)]
    [InlineData("Диспетчер", "New", "InProgress", false)]
    [InlineData("Механик", "New", "InProgress", true)]
    [InlineData("Механик", "InProgress", "Completed", true)]
    [InlineData("Механик", "New", "Cancelled", false)]
    [InlineData("Наблюдатель", "New", "InProgress", false)]
    [InlineData("Unknown", "New", "Cancelled", false)]
    public void RoleMatrix(string role, string from, string to, bool allowed) =>
        Assert.Equal(allowed, RepairRules.CanChange(role, from, to));

    [Fact]
    public void CreationBoundaries()
    {
        Assert.True(RepairRules.ValidInput(1,null,new string('x',160),new string('y',4000),"High"));
        Assert.False(RepairRules.ValidInput(0,1,"a","b","Normal"));
        Assert.False(RepairRules.ValidInput(1,-1,"a","b","Normal"));
        Assert.False(RepairRules.ValidInput(1,1,"a","b","Other"));
        Assert.False(RepairRules.ValidInput(1,1,"a","  ","Low"));
        Assert.False(RepairRules.ValidInput(1,1,"a",new string('y',4001),"Low"));
        foreach (var title in new[] {" ", "a\nb", new string('x',161)})
            Assert.False(RepairRules.ValidInput(1,null,title,"b","Normal"));
    }

    [SqlFact]
    public Task DirectIsolation() => Scenario(["Диспетчер","Механик","Администратор","Наблюдатель"], async actors =>
    {
        var sender = actors[0];
        var recipient = actors[1];
        var path = $"/api/direct/{recipient.Id}/messages";
        var msg = new { clientMessageId = Guid.NewGuid(), text = Guid.NewGuid().ToString(), senderUserId = actors[2].Id };
        (await sender.Client.PostAsJsonAsync(path,msg)).EnsureSuccessStatusCode();
        (await sender.Client.PostAsJsonAsync(path,msg)).EnsureSuccessStatusCode();
        var inbox = $"/api/direct/{sender.Id}/messages";
        var page = await recipient.Client.GetFromJsonAsync<JsonElement>(inbox);
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(sender.Id,item.GetProperty("senderUserId").GetInt32());
        Assert.Equal(1,page.GetProperty("unread").GetInt32());
        var read = new {messageId = item.GetProperty("messageId").GetInt32()};
        Assert.DoesNotContain(msg.text,await actors[2].Client.GetStringAsync(inbox));
        Assert.Equal(HttpStatusCode.BadRequest,(await actors[2].Client.PutAsJsonAsync(inbox+"/read",read)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await actors[3].Client.GetAsync(inbox)).StatusCode);
        (await recipient.Client.PutAsJsonAsync(inbox+"/read",read)).EnsureSuccessStatusCode();
        Assert.Equal(0,(await recipient.Client.GetFromJsonAsync<JsonElement>(inbox)).GetProperty("unread").GetInt32());
    });

    [SqlFact]
    public async Task ConstraintsAndRollback()
    {
        await using var db = new SqlConnection(Connection);
        await db.OpenAsync();
        var id = Guid.NewGuid();
        const string insert = """
            INSERT DirectMessages(SenderUserId,RecipientUserId,ClientMessageId,Text,CreatedAtUtc)
            VALUES(2,3,@key,N'rollback fixture',SYSUTCDATETIME())
            """;
        await using (var tx = db.BeginTransaction())
        {
            await using var cmd = new SqlCommand(insert,db,tx);
            cmd.Parameters.AddWithValue("@key",id);
            await cmd.ExecuteNonQueryAsync();
            var duplicate = await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains(duplicate.Number,new[]{2601,2627});
            await tx.RollbackAsync();
        }
        await using var verify = new SqlCommand("SELECT COUNT(*) FROM DirectMessages WHERE ClientMessageId=@key",db);
        verify.Parameters.AddWithValue("@key",id);
        Assert.Equal(0,(int)(await verify.ExecuteScalarAsync())!);
        await using var rollback = db.BeginTransaction();
        await using var invalid = new SqlCommand(insert.Replace("VALUES(2,3,", "VALUES(2,-1,"),db,rollback);
        invalid.Parameters.AddWithValue("@key",id);
        Assert.Equal(547,(await Assert.ThrowsAsync<SqlException>(() => invalid.ExecuteNonQueryAsync())).Number);
        await rollback.RollbackAsync();
    }
}
