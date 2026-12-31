using FleetManagement.Models;

namespace FleetManagement.Services;

public sealed partial class CatalogEditService
{
    public CatalogEditService(AccessService access, UserSession session) : this(access, session, DatabaseFactory.Create) { }
}

public sealed partial class CatalogService
{
    public CatalogService(AccessService access, UserSession session) : this(access, session, DatabaseFactory.Create) { }
}

public sealed partial class VehicleStore
{
    public VehicleStore(AccessService access, UserSession session) { this.session = session; createContext = DatabaseFactory.Create; }
    internal VehicleStore() => createContext = DatabaseFactory.Create;
}

public sealed partial class MaintenanceReportService
{
    public MaintenanceReportService(AccessService access, UserSession session) : this(access, session, DatabaseFactory.Create) { }
}

public sealed partial class FleetReportService
{
    public FleetReportService(AccessService access, UserSession session) : this(access, session, DatabaseFactory.Create) { }
}
