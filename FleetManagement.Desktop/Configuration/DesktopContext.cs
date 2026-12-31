using Microsoft.EntityFrameworkCore;

namespace FleetManagement.Models;

public partial class FleetDbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
            optionsBuilder.UseSqlServer(Configuration.DatabaseSettings.GetConnectionString());
    }
}
