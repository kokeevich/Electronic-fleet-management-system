namespace FleetManagement.Models;

public static class RepairRules
{
    public static bool Allows(string from, string to, bool assigned) => (from, to) switch
    {
        ("New", "InProgress") or ("InProgress", "Completed") => assigned,
        ("New" or "InProgress", "Cancelled") => true,
        _ => false
    };
}
