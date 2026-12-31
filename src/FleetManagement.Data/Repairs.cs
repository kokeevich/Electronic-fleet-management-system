using Microsoft.EntityFrameworkCore;

namespace FleetManagement.Models;

public partial class FleetDbContext
{
    public DbSet<RepairRequest> RepairRequests => Set<RepairRequest>();

    private static void ConfigureRepairs(ModelBuilder model)
    {
        var request = model.Entity<RepairRequest>();
        request.ToTable("RepairRequests").HasKey(x => x.RequestId);
        request.Property(x => x.Version).IsRowVersion();
        request.Property(x => x.Title).HasMaxLength(160);
        request.Property(x => x.Description).HasMaxLength(4000);
        request.Property(x => x.Status).HasColumnType("varchar(16)");
        request.Property(x => x.Priority).HasColumnType("varchar(12)");
        request.HasMany(x => x.History).WithOne().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.NoAction);
        request.HasMany(x => x.Assignments).WithOne().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.NoAction);
        var status = model.Entity<StatusChange>();
        status.ToTable("RepairRequestStatusHistory").HasKey(x => x.HistoryId);
        status.Property(x => x.PreviousStatus).HasColumnType("varchar(16)");
        status.Property(x => x.NewStatus).HasColumnType("varchar(16)");
        model.Entity<MechanicChange>().ToTable("RepairRequestAssignments").HasKey(x => x.AssignmentId);
    }
}
