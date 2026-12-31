using Microsoft.EntityFrameworkCore;
namespace FleetManagement.Models;

public sealed class RequestMessage
{
    public int MessageId { get; set; }
    public int RequestId { get; set; }
    public int SenderUserId { get; set; }
    public Guid ClientMessageId { get; set; }
    public required string Text { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class MessageRead
{
    public int RequestId { get; set; }
    public int UserId { get; set; }
    public int LastMessageId { get; set; }
}

public partial class FleetDbContext
{
    public DbSet<RequestMessage> Messages => Set<RequestMessage>();
    public DbSet<MessageRead> Reads => Set<MessageRead>();

    private static void ConfigureChat(ModelBuilder model)
    {
        var message = model.Entity<RequestMessage>();
        message.ToTable("RepairRequestMessages").HasKey(m => m.MessageId);
        message.Property(m => m.Text).HasMaxLength(2000);
        message.HasIndex(m => new {m.SenderUserId,m.ClientMessageId}).IsUnique();
        message.HasIndex(m => new {m.RequestId,m.MessageId}).IsUnique();
        model.Entity<MessageRead>().ToTable("RepairRequestMessageReads").HasKey(r => new {r.RequestId,r.UserId});
    }
}
