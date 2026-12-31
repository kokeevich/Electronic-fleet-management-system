using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class WebTests
{
    [SqlFact]
    public Task RepairChatDelivery() => Scenario(["Диспетчер","Механик","Механик","Наблюдатель"], async a =>
    {
        var row = await New(a[0],a[1].Id);
        var path = row.Url + "/messages";
        var dispatcher = a[0].Client;
        var mechanic = a[1].Client;
        var other = a[2].Client;
        var msg = new { text = "Проверка", clientMessageId = Guid.NewGuid(), senderUserId = a[2].Id };
        Assert.Equal(HttpStatusCode.Forbidden,(await a[3].Client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await other.PostAsJsonAsync(path,msg)).StatusCode);
        var responses = await Task.WhenAll(dispatcher.PostAsJsonAsync(path,msg),dispatcher.PostAsJsonAsync(path,msg));
        foreach (var response in responses) response.EnsureSuccessStatusCode();
        Assert.Equal(await responses[0].Content.ReadAsStringAsync(),await responses[1].Content.ReadAsStringAsync());
        var page = await mechanic.GetFromJsonAsync<JsonElement>(path);
        var items = page.GetProperty("items");
        Assert.Equal(1,items.GetArrayLength());
        Assert.Equal(a[0].Id,items[0].GetProperty("senderUserId").GetInt32());
        var first = items[0].GetProperty("messageId").GetInt32();
        Assert.Equal(1,page.GetProperty("unread").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict,(await dispatcher.PostAsJsonAsync(path,new {
            msg.clientMessageId,text="Другое сообщение" })).StatusCode);
        (await dispatcher.PostAsJsonAsync(path,new {clientMessageId=Guid.NewGuid(),text="Второе"})).EnsureSuccessStatusCode();
        var next = await mechanic.GetFromJsonAsync<JsonElement>(path+"?after="+first);
        var second = next.GetProperty("items")[0].GetProperty("messageId").GetInt32();
        var prior = await mechanic.GetFromJsonAsync<JsonElement>(path+"?before="+second+"&size=1");
        Assert.Equal(first,prior.GetProperty("items")[0].GetProperty("messageId").GetInt32());
        var count = await mechanic.GetFromJsonAsync<JsonElement>(row.Url);
        Assert.Equal(2,count.GetProperty("unread").GetInt32());
        var another = await New(a[0],a[1].Id);
        Assert.Equal(HttpStatusCode.BadRequest,(await mechanic.PutAsJsonAsync(another.Url+"/messages/read",
            new {messageId=second})).StatusCode);
        foreach (var messageId in new[]{second,first})
            (await mechanic.PutAsJsonAsync(path+"/read",new {messageId,userId=a[2].Id})).EnsureSuccessStatusCode();
        Assert.Equal(0,(await mechanic.GetFromJsonAsync<JsonElement>(row.Url)).GetProperty("unread").GetInt32());
        (await Assign(a[0],row,a[2].Id)).EnsureSuccessStatusCode();
        Assert.Equal(2,(await other.GetFromJsonAsync<JsonElement>(row.Url)).GetProperty("unread").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound,(await mechanic.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await mechanic.PutAsJsonAsync(path+"/read",new {messageId=second})).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await mechanic.PostAsJsonAsync(path,msg)).StatusCode);
    });

    [SqlFact]
    public Task RepairChatLimits() => Scenario(["Диспетчер"], async a =>
    {
        var path = (await New(a[0])).Url + "/messages";
        var client = a[0].Client;
        foreach (var text in new[]{"  ",new string('x',2001)})
            Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsJsonAsync(path,
                new {text,clientMessageId=Guid.NewGuid()})).StatusCode);
        var msg = new {text="Проверка",clientMessageId=Guid.NewGuid()};
        for (int i=0;i<28;i++) (await client.PostAsJsonAsync(path,msg)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.TooManyRequests,(await client.PostAsJsonAsync(path,msg)).StatusCode);
        Assert.Equal(1,(await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").GetArrayLength());
    });
}
