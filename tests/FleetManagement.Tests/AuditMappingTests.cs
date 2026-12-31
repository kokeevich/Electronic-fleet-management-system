using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetManagement.Models;

namespace FleetManagement.Tests;

public class AuditMappingTests
{
    [Fact]
    public void SqlServerAuditTableMatchesInstallationScript()
    {
        using var db = new FleetDbContext(new DbContextOptionsBuilder<FleetDbContext>()
            .UseSqlServer("Server=localhost;Database=unused;Integrated Security=true").Options);
        Assert.Equal("AuditLog", db.Model.FindEntityType(typeof(AuditLog))!.GetTableName());
    }
}
