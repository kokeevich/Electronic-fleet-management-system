using System.Collections.Concurrent;
using System.Security.Claims;
using FleetManagement.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

internal sealed class Connections : ConcurrentDictionary<string,string> { }

internal sealed class RequestHub(Connections connections) : Hub
{
    public override Task OnConnectedAsync()
    {
        connections[Context.ConnectionId] = Context.User!.FindFirstValue(ClaimTypes.Sid)!;
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? error)
    {
        connections.TryRemove(Context.ConnectionId, out _);
        return base.OnDisconnectedAsync(error);
    }
}

internal sealed class RequestEvents(Connections connections, IMemoryCache cache,
    IHubContext<RequestHub> hub, FleetDbContext db, ILogger<RequestEvents> log)
{
    public async Task Direct(int sender,int recipient)
    {
        if(connections.IsEmpty)return;
        try
        {
            var allowed=await DirectChat.Staff(db).Where(u=>u.UserId==sender || u.UserId==recipient)
                .Select(u=>new {u.UserId,Role=u.Role.Name,Version=EF.Property<byte[]>(u,"AccessVersion")})
                .ToDictionaryAsync(u=>u.UserId);
            foreach(var pair in connections)
            {
                if(cache.TryGetValue<WebAuth.Ticket>(pair.Value,out var t) && t!=null &&
                    allowed.TryGetValue(t.UserId,out var u) && t.Role==u.Role && t.Version.SequenceEqual(u.Version))
                    await hub.Clients.Client(pair.Key).SendAsync("DirectChanged",t.UserId==sender?recipient:sender);
            }
        }
        catch(Exception){ log.LogWarning("Direct chat update unavailable"); }
    }

    public async Task Publish(int id, string kind)
    {
        if (connections.IsEmpty) return;
        try
        {
            // Re-evaluate the assignment and all active session versions on every event.
            var recipients = await (from r in db.RepairRequests
                from u in db.Users
                where r.RequestId == id && (u.Role.Name == "Администратор" ||
                    u.Role.Name == "Диспетчер" && u.UserId == r.CreatedByUserId ||
                    u.Role.Name == "Механик" && u.UserId == r.AssignedMechanicUserId)
                select new { u.UserId, Role = u.Role.Name, Version = EF.Property<byte[]>(u,"AccessVersion") })
                .ToDictionaryAsync(x => x.UserId);
            var targets = connections.Where(pair =>
                cache.TryGetValue<WebAuth.Ticket>(pair.Value, out var ticket) && ticket != null &&
                recipients.TryGetValue(ticket.UserId, out var account) && account.Role == ticket.Role &&
                account.Version.SequenceEqual(ticket.Version)).Select(p => p.Key).ToArray();
            if (targets.Length > 0)
                await hub.Clients.Clients(targets).SendAsync("RequestChanged", id, kind);
        }
        catch (Exception)
        {
            // The committed operation must not be reported as failed on a delivery error.
            log.LogWarning("Live update unavailable for request {RequestId}",id);
        }
    }
}
