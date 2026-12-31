namespace FleetManagement.Services;

public sealed partial class NotificationService
{
    public NotificationService(AccessService access, UserSession session) : this(access, session, DatabaseFactory.Create) { }
}
