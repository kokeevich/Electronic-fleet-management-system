using Microsoft.EntityFrameworkCore;

namespace FleetManagement.Models;

public partial class FleetDbContext
{
    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        ConfigureRepairs(modelBuilder);
        ConfigureChat(modelBuilder);
        var user = modelBuilder.Entity<User>();
        user.Property<bool>("IsBlocked");
        user.Property<byte[]>("AccessVersion").IsRowVersion();
        user.HasQueryFilter(u => !EF.Property<bool>(u, "IsBlocked"));
    }
}
