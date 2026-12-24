using System.Text.Json;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace CafePreorder.Api.Features;

/// <summary>The channel that tells a customer their order is ready. Only a logged stub exists (no real SMS).</summary>
public interface INotificationSender
{
    /// <summary>Sends the notification for one outbox message. Must be idempotent on messageId.</summary>
    Task<bool> SendOrderReadyAsync(Guid messageId, Order order, CancellationToken ct);
}

/// <summary>
/// Stub channel. It records each message id in SentNotifications before "sending" (logging), and a message id it
/// has seen before is skipped. That makes the receiver idempotent, so redelivery never notifies twice (AC-18).
/// A real SMS provider would take the message id as its idempotency key in the same way.
/// </summary>
public sealed class LoggedNotificationSender(AppDbContext db, TimeProvider clock, ILogger<LoggedNotificationSender> logger)
    : INotificationSender
{
    public async Task<bool> SendOrderReadyAsync(Guid messageId, Order order, CancellationToken ct)
    {
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SentNotifications" ("MessageId", "ShopId", "OrderId", "Channel", "SentUtc")
            VALUES ({messageId}, {order.ShopId}, {order.Id}, 'sms-stub', {clock.GetUtcNow().UtcDateTime})
            ON CONFLICT ("MessageId") DO NOTHING
            """, ct);
        if (inserted == 0)
        {
            logger.LogInformation("Notification for message {MessageId} already sent; skipping duplicate", messageId);
            return false;
        }
        // The phone number is never logged.
        logger.LogInformation("SMS (stub): order {OrderCode} for {FirstName} is ready", order.Code, order.CustomerFirstName);
        return true;
    }
}

/// <summary>
/// Delivers outbox messages at least once. Messages are claimed with FOR UPDATE SKIP LOCKED and a lease
/// (LockedUntilUtc), so two dispatcher instances never pick up the same message at the same time; a message whose
/// dispatcher died is picked up again when its lease runs out.
/// </summary>
public sealed class OutboxDispatcher(AppDbContext db, INotificationSender sender, TimeProvider clock, ILogger<OutboxDispatcher> logger)
{
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    public async Task<int> DispatchBatchAsync(int batchSize = 20, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var claimed = await db.OutboxMessages
            .FromSqlInterpolated($"""
                UPDATE "OutboxMessages" SET "LockedUntilUtc" = {now + Lease}, "Attempts" = "Attempts" + 1
                WHERE "Id" IN (
                    SELECT "Id" FROM "OutboxMessages"
                    WHERE "ProcessedUtc" IS NULL AND ("LockedUntilUtc" IS NULL OR "LockedUntilUtc" < {now})
                    ORDER BY "CreatedUtc"
                    LIMIT {batchSize}
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """)
            .IgnoreQueryFilters() // Allowed here: the dispatcher works across all shops.
            .AsNoTracking()
            .AsAsyncEnumerable()
            .ToListAsync(ct);

        var done = 0;
        foreach (var message in claimed)
        {
            try
            {
                if (message.Type == StaffOrderService.OrderReadyMessage)
                {
                    var orderId = JsonDocument.Parse(message.Payload).RootElement.GetProperty("orderId").GetGuid();
                    var order = await db.Orders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId, ct);
                    await sender.SendOrderReadyAsync(message.Id, order, ct);
                }
                await db.OutboxMessages.IgnoreQueryFilters().Where(m => m.Id == message.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(m => m.ProcessedUtc, clock.GetUtcNow().UtcDateTime)
                                              .SetProperty(m => m.LastError, (string?)null), ct);
                done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Left unprocessed; it is retried when the lease expires.
                logger.LogError(ex, "Outbox message {MessageId} failed on attempt {Attempt}", message.Id, message.Attempts);
                await db.OutboxMessages.IgnoreQueryFilters().Where(m => m.Id == message.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(m => m.LastError, ex.Message), ct);
            }
        }
        return done;
    }
}

public sealed class OutboxWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<OutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(config.GetValue("Outbox:IntervalSeconds", 2));
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(ct: stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Outbox dispatch loop failed; will retry");
            }
        }
    }
}
