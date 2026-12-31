using Microsoft.EntityFrameworkCore;

namespace FleetManagement.Models;

[PrimaryKey(nameof(MessageId))]
public sealed class DirectMessage
{
    public int MessageId { get; set; }
    public int SenderUserId { get; set; }
    public int RecipientUserId { get; set; }
    public Guid ClientMessageId { get; set; }
    public required string Text { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? ReadAtUtc { get; set; }
}

public partial class FleetDbContext
{
    public DbSet<DirectMessage> DirectMessages => Set<DirectMessage>();
}
