namespace FleetManagement.Models;

public static class RepairRules
{
    public static bool CanChange(string role, string from, string to) => role switch
    {
        "Администратор" => true,
        "Диспетчер" => from == "New" && to == "Cancelled",
        "Механик" => to != "Cancelled",
        _ => false
    };

    public static bool ValidInput(int vehicleId, int? mechanicId, string? title, string? description, string? priority) =>
        vehicleId > 0 && (mechanicId is null or > 0) &&
        !string.IsNullOrWhiteSpace(title) && title.Length <= 160 && !title.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(description) && description.Length <= 4000 &&
        priority is "Low" or "Normal" or "High" or "Urgent";

    public static bool Allows(string from, string to, bool assigned) => (from, to) switch
    {
        ("New", "InProgress") or ("InProgress", "Completed") => assigned,
        ("New" or "InProgress", "Cancelled") => true,
        _ => false
    };
}
