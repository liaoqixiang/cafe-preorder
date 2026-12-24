using System.Text.Json;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CafePreorder.Api.Features;

public sealed record ChangeStatusRequest(OrderStatus? Status, int? Version);

public sealed class StaffOrderService(AppDbContext db, TimeProvider clock, BoardNotifier board)
{
    public const string OrderReadyMessage = "order.ready";

    public async Task<List<StaffOrderDto>> ListAsync(DateOnly localDate, CancellationToken ct)
    {
        var rows = await (from o in db.Orders.AsNoTracking()
                          join s in db.PickupSlots.AsNoTracking() on o.SlotId equals s.Id
                          where s.LocalDate == localDate
                          orderby s.StartUtc, o.CreatedUtc
                          select new { Order = o, s.StartUtc }).ToListAsync(ct);
        return rows.Select(r => OrderService.ToStaffDto(r.Order, r.StartUtc)).ToList();
    }

    /// <summary>
    /// Changes an order's status. The caller sends the version it last saw; a different current version means
    /// someone else changed the order first, and nothing is written (AC-14). Cancelling gives the place back to
    /// the slot (AC-15). Moving to Ready writes the outbox message in the same transaction (AC-17).
    /// </summary>
    public async Task<IResult> ChangeStatusAsync(Guid orderId, ChangeStatusRequest request, CancellationToken ct)
    {
        if (request.Status is not { } next || request.Version is not { } seenVersion)
            return Problems.Validation("status", "Send the new status and the version you last saw.");

        // Join to an ambient transaction when one exists, so a caller (or a test) can roll the whole change back.
        var ownTx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is null) return Problems.NotFound("Order");
            var slotStart = await db.PickupSlots.Where(s => s.Id == order.SlotId).Select(s => s.StartUtc).SingleAsync(ct);

            if (order.Version != seenVersion)
                return Stale(order, slotStart);
            if (!Order.CanMove(order.Status, next))
                return Problems.Create(409, ErrorCodes.InvalidTransition,
                    $"An order that is {order.Status} cannot be moved to {next}.");

            var now = clock.GetUtcNow().UtcDateTime;
            order.MoveTo(next, now);

            if (next == OrderStatus.Cancelled)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "PickupSlots" SET "Booked" = "Booked" - 1
                    WHERE "Id" = {order.SlotId} AND "ShopId" = {order.ShopId} AND "Booked" > 0
                    """, ct);

            if (next == OrderStatus.Ready)
                db.OutboxMessages.Add(new OutboxMessage
                {
                    Id = Guid.NewGuid(),
                    ShopId = order.ShopId,
                    Type = OrderReadyMessage,
                    Payload = JsonSerializer.Serialize(new { orderId = order.Id }),
                    CreatedUtc = now,
                });

            try
            {
                // Version is a concurrency token: the UPDATE includes WHERE "Version" = <the value we read>.
                // If another request changed the order between our read and this write, no row matches.
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                if (ownTx is not null) await ownTx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                var fresh = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, ct);
                return Stale(fresh, slotStart);
            }

            if (ownTx is not null) await ownTx.CommitAsync(ct);

            var dto = OrderService.ToStaffDto(order, slotStart);
            if (ownTx is not null) await board.OrderChangedAsync(order.ShopId, dto);
            return Results.Ok(dto);
        }
        finally
        {
            if (ownTx is not null) await ownTx.DisposeAsync();
        }
    }

    private static IResult Stale(Order current, DateTime slotStart) =>
        Problems.Create(409, ErrorCodes.StaleVersion, "Someone else changed this order first.",
            "Here is the order as it is now. Check it and try again if you still need to.",
            new Dictionary<string, object?> { ["order"] = OrderService.ToStaffDto(current, slotStart) });
}
