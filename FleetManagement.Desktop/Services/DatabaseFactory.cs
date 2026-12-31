using Microsoft.EntityFrameworkCore;
using FleetManagement.Configuration;
using FleetManagement.Models;

namespace FleetManagement.Services;

public static class DatabaseFactory
{
    public static FleetDbContext Create() => new(
        new DbContextOptionsBuilder<FleetDbContext>()
            .UseSqlServer(DatabaseSettings.GetConnectionString(), sql => sql.CommandTimeout(15))
            .Options);
}
