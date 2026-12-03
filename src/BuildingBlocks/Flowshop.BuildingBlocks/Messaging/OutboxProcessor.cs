using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flowshop.BuildingBlocks.Messaging;

public sealed class OutboxOptions
{
    /// <summary>Off in tests (in-memory databases can't lock rows). On in every real deployment.</summary>
    public bool Enabled { get; set; } = true;
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);
    public int BatchSize { get; set; } = 20;
    public int MaxAttempts { get; set; } = 10;
}

/// <summary>
/// Background worker that delivers one module's outbox. Any number of app instances can run it:
/// each claims a batch with <c>FOR UPDATE SKIP LOCKED</c>, so two workers never take the same message.
/// </summary>
public sealed class OutboxProcessor<TContext>(
    IServiceScopeFactory scopes,
    MessageTypeRegistry registry,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<OutboxProcessor<TContext>> logger) : BackgroundService
    where TContext : DbContext
{
    public static readonly ActivitySource Activity = new("Flowshop.Outbox");
    private static readonly Meter Meter = new("Flowshop.Outbox");
    private static readonly Counter<long> Handled = Meter.CreateCounter<long>("flowshop.outbox.handled");
    private static readonly Counter<long> Failed = Meter.CreateCounter<long>("flowshop.outbox.failed");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;

        while (!stoppingToken.IsCancellationRequested)
        {
            int count;
            try
            {
                count = await ProcessBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Outbox {Context}: batch failed; will retry", typeof(TContext).Name);
                count = 0;
            }

            // A full batch means there is probably more waiting: go again straight away.
            if (count < options.Value.BatchSize)
            {
                try { await Task.Delay(options.Value.PollInterval, clock, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>Claims, handles and marks one batch. Public so tests can drive it directly.</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var table = $"\"{db.Model.GetDefaultSchema()}\".\"{OutboxModelBuilderExtensions.TableName}\"";

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The table name comes from the model (a code constant), never from input; values are parameters.
        var sql = $$"""
            SELECT * FROM {{table}}
            WHERE "ProcessedAt" IS NULL AND "NextAttemptAt" <= {0}
            ORDER BY "NextAttemptAt"
            LIMIT {1}
            FOR UPDATE SKIP LOCKED
            """;
        var batch = await db.Set<OutboxMessage>()
            .FromSqlRaw(sql, clock.GetUtcNow(), options.Value.BatchSize)
            .ToListAsync(ct);

        foreach (var message in batch)
        {
            using var activity = Activity.StartActivity($"outbox handle {message.Type}");
            try
            {
                await DispatchAsync(message, ct);
                message.MarkProcessed(clock.GetUtcNow());
                Handled.Add(1, new KeyValuePair<string, object?>("type", message.Type));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Outbox message {Id} ({Type}) failed on attempt {Attempt}", message.Id, message.Type, message.Attempts + 1);
                message.MarkFailed(ex.Message, clock.GetUtcNow(), options.Value.MaxAttempts);
                Failed.Add(1, new KeyValuePair<string, object?>("type", message.Type));
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return batch.Count;
    }

    private async Task DispatchAsync(OutboxMessage message, CancellationToken ct)
    {
        var type = registry.Find(message.Type);
        if (type is null)
        {
            logger.LogWarning("No .NET type registered for outbox message type {Type}; skipping {Id}", message.Type, message.Id);
            return;
        }

        var payload = JsonSerializer.Deserialize(message.Payload, type, OutboxDbContextExtensions.Json)
            ?? throw new InvalidOperationException("Empty message payload.");

        // Each message gets its own scope (fresh DbContexts, fresh tenant context).
        await using var scope = scopes.CreateAsyncScope();
        var handlerType = typeof(IMessageHandler<>).MakeGenericType(type);
        var handlers = scope.ServiceProvider.GetServices(handlerType).ToList();
        if (handlers.Count == 0)
            logger.LogDebug("No handler for {Type}; marking {Id} done", message.Type, message.Id);

        var handle = handlerType.GetMethod(nameof(IMessageHandler<IMessage>.HandleAsync))!;
        // DoNotWrapExceptions: a handler that throws straight away is recorded with its own error,
        // not "Exception has been thrown by the target of an invocation".
        foreach (var handler in handlers)
            await (Task)handle.Invoke(handler, BindingFlags.DoNotWrapExceptions, binder: null, [payload, ct], culture: null)!;
    }
}
