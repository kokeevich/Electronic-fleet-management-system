using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

public class InternalEndpointTests
{
    [Theory]
    [InlineData("localhost", "192.0.2.1", "/")]
    [InlineData("localhost", "192.0.2.1", "/api/auth/csrf")]
    [InlineData("localhost", "192.0.2.1", "/hubs/requests")]
    [InlineData("external.invalid", "127.0.0.1", "/phone.html")]
    public async Task RejectsRemoteClientsAndUnknownHosts(string host, string peer, string path)
    {
        await using var factory = new WebApplicationFactory<Program>();
        var response = await factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            context.Request.Host = new HostString(host);
            context.Request.Scheme = "https";
            context.Request.Method = "GET";
            context.Request.Path = path;
        });
        Assert.Equal(404, response.Response.StatusCode);
    }

    [Theory]
    [InlineData("Development", "live", "127.0.0.1", 200)]
    [InlineData("Development", "ready", "127.0.0.1", 503)]
    [InlineData("Development", "vehicles", "127.0.0.1", 404)]
    [InlineData("Development", "vehicles", "192.0.2.1", 404)]
    [InlineData("Production", "vehicles", "127.0.0.1", 404)]
    public async Task InternalRoutes(string environment, string route, string address, int expected)
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseEnvironment(environment)
                .UseSetting("ConnectionStrings:Fleet", ""));
        var uri = new Uri("http://localhost/internal/" + route);
        var response = await factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(address);
            context.Request.Host = new HostString(uri.Host);
            context.Request.Method = "GET";
            context.Request.Path = uri.AbsolutePath;
            context.Request.QueryString = new QueryString(uri.Query);
        });
        Assert.Equal(expected, response.Response.StatusCode);
    }
}
