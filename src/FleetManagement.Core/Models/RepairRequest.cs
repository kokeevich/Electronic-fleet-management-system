namespace FleetManagement.Models;

public sealed class RepairRequest
{
    public int RequestId { get; set; }
    public int VehicleId { get; set; }
    public int CreatedByUserId { get; set; }
    public int? AssignedMechanicUserId { get; set; }
    public required string Title { get; set; }
    public required string Description { get; set; }
    public string Status { get; set; } = "New";
    public string Priority { get; set; } = "Normal";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
    public List<StatusChange> History { get; } = [];
    public List<MechanicChange> Assignments { get; } = [];

    public void RecordStatus(string next, int actor, DateTimeOffset now)
    {
        History.Add(new StatusChange {
            PreviousStatus = RequestId == 0 ? null : Status, NewStatus = next,
            ChangedByUserId = actor, ChangedAtUtc = now
        });
        Status = next;
        UpdatedAtUtc = now;
        if (next is "Completed" or "Cancelled") ClosedAtUtc = now;
    }

    public void Assign(int? mechanic, int actor, DateTimeOffset now)
    {
        Assignments.Add(new MechanicChange {
            PreviousMechanicId = AssignedMechanicUserId, MechanicId = mechanic,
            ChangedByUserId = actor, ChangedAtUtc = now
        });
        AssignedMechanicUserId = mechanic;
        UpdatedAtUtc = now;
    }
}

public sealed class StatusChange
{
    public int HistoryId { get; set; }
    public int RequestId { get; set; }
    public string? PreviousStatus { get; set; }
    public required string NewStatus { get; set; }
    public int ChangedByUserId { get; set; }
    public DateTimeOffset ChangedAtUtc { get; set; }
}

public sealed class MechanicChange
{
    public int AssignmentId { get; set; }
    public int RequestId { get; set; }
    public int? PreviousMechanicId { get; set; }
    public int? MechanicId { get; set; }
    public int ChangedByUserId { get; set; }
    public DateTimeOffset ChangedAtUtc { get; set; }
}
