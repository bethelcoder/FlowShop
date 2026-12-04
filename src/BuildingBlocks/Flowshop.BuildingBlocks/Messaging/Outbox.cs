using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.BuildingBlocks.Messaging;

/// <summary>A message waiting to be handled. Lives in the same schema as the module that wrote it.</summary>
public sealed class OutboxMessage
{
    private OutboxMessage() { } // EF

    public OutboxMessage(string type, string payload, DateTimeOffset now, DateTimeOffset? notBefore = null)
    {
        Id = Guid.CreateVersion7();
        Type = type;
        Payload = payload;
        OccurredAt = now;
        NextAttemptAt = notBefore is { } later && later > now ? later : now;
    }

    public Guid Id { get; private set; }
    public string Type { get; private set; } = default!;
    public string Payload { get; private set; } = default!;
    public DateTimeOffset OccurredAt { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset? ProcessedAt { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }

    public void MarkProcessed(DateTimeOffset now) => ProcessedAt = now;

    /// <summary>Retries with growing delays (30s, 1m, 2m ... capped at 1h); gives up after <paramref name="maxAttempts"/>.</summary>
    public void MarkFailed(string error, DateTimeOffset now, int maxAttempts)
    {
        Attempts++;
        LastError = error.Length > 2000 ? error[..2000] : error;
        if (Attempts >= maxAttempts)
        {
            ProcessedAt = now;
            LastError = "gave up: " + LastError;
            return;
        }
        var delay = TimeSpan.FromSeconds(Math.Min(3600, 15 * Math.Pow(2, Attempts)));
        NextAttemptAt = now + delay;
    }
}

public static class OutboxModelBuilderExtensions
{
    public const string TableName = "outbox_messages";

    /// <summary>Adds the outbox table to a module's DbContext (in that context's default schema).</summary>
    public static ModelBuilder AddOutbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(o =>
        {
            o.ToTable(TableName);
            o.HasKey(x => x.Id);
            o.Property(x => x.Type).HasMaxLength(200).IsRequired();
            o.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
            o.Property(x => x.LastError).HasMaxLength(2100);
            // The worker only ever looks for unprocessed messages that are due.
            o.HasIndex(x => x.NextAttemptAt).HasFilter("\"ProcessedAt\" IS NULL");
        });
        return modelBuilder;
    }
}

public static class OutboxDbContextExtensions
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Queues a message in this context's outbox. It is saved by the next SaveChanges, in the same
    /// transaction as the business data, so the message exists if and only if the change does.
    /// </summary>
    public static void Enqueue<TMessage>(this DbContext db, TMessage message, DateTimeOffset? now = null)
        where TMessage : IMessage =>
        db.Set<OutboxMessage>().Add(new OutboxMessage(
            MessageTypeAttribute.NameOf(typeof(TMessage)),
            JsonSerializer.Serialize(message, Json),
            now ?? DateTimeOffset.UtcNow));

    /// <summary>
    /// Queues a message that must not be handled before <paramref name="notBefore"/> (e.g. "cancel this order
    /// if it is still unpaid in an hour"). Saved with the business data, exactly like <see cref="Enqueue{TMessage}"/>.
    /// </summary>
    public static void EnqueueDelayed<TMessage>(this DbContext db, TMessage message, DateTimeOffset now, DateTimeOffset notBefore)
        where TMessage : IMessage =>
        db.Set<OutboxMessage>().Add(new OutboxMessage(
            MessageTypeAttribute.NameOf(typeof(TMessage)),
            JsonSerializer.Serialize(message, Json),
            now, notBefore));
}
