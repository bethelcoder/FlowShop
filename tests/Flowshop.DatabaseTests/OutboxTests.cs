using System.Collections.Concurrent;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.DatabaseTests;

[MessageType("tests.ping.v1")]
public sealed record Ping(Guid Id) : IMessage;

[MessageType("tests.explode.v1")]
public sealed record Explode(Guid Id) : IMessage;

public sealed class PingHandler : IMessageHandler<Ping>
{
    public static readonly ConcurrentDictionary<Guid, int> Seen = new();

    public async Task HandleAsync(Ping message, CancellationToken ct)
    {
        Seen.AddOrUpdate(message.Id, 1, (_, n) => n + 1);
        await Task.Delay(20, ct); // keep batches in flight long enough to overlap
    }
}

public sealed class ExplodeHandler : IMessageHandler<Explode>
{
    public Task HandleAsync(Explode message, CancellationToken ct) => throw new InvalidOperationException("mail server down");
}

/// <summary>The outbox on real Postgres: many workers, each message handled once; failures retried later.</summary>
[Collection(DatabaseCollection.Name)]
public class OutboxTests(PostgresFixture db)
{
    [Fact]
    public async Task Parallel_workers_handle_every_message_exactly_once()
    {
        var ids = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid()).ToList();
        await using (var scope = db.App.Services.CreateAsyncScope())
        {
            var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            foreach (var id in ids) tenancy.Enqueue(new Ping(id));
            await tenancy.SaveChangesAsync();
        }

        // Four "instances" racing for the same table.
        var processor = db.App.Services.GetRequiredService<OutboxProcessor<TenancyDbContext>>();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            while (await processor.ProcessBatchAsync(CancellationToken.None) > 0) { }
        })));

        Assert.All(ids, id => Assert.Equal(1, PingHandler.Seen.GetValueOrDefault(id)));

        await using var check = db.App.Services.CreateAsyncScope();
        var pending = await check.ServiceProvider.GetRequiredService<TenancyDbContext>().Set<OutboxMessage>()
            .CountAsync(m => m.ProcessedAt == null && m.Type == "tests.ping.v1");
        Assert.Equal(0, pending);
    }

    [Fact]
    public async Task A_failing_message_is_kept_and_retried_later()
    {
        var id = Guid.NewGuid();
        await using (var scope = db.App.Services.CreateAsyncScope())
        {
            var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            tenancy.Enqueue(new Explode(id));
            await tenancy.SaveChangesAsync();
        }

        var processor = db.App.Services.GetRequiredService<OutboxProcessor<TenancyDbContext>>();
        while (await processor.ProcessBatchAsync(CancellationToken.None) > 0) { }

        await using var check = db.App.Services.CreateAsyncScope();
        var message = (await check.ServiceProvider.GetRequiredService<TenancyDbContext>().Set<OutboxMessage>()
            .Where(m => m.Type == "tests.explode.v1").ToListAsync())
            .Single(m => m.Payload.Contains(id.ToString()));
        Assert.Null(message.ProcessedAt);
        Assert.Equal(1, message.Attempts);
        Assert.Contains("mail server down", message.LastError);
        Assert.True(message.NextAttemptAt > DateTimeOffset.UtcNow);
    }
}
