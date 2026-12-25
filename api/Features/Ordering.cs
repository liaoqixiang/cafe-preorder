using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CafePreorder.Api.Features;

public sealed record OrderLineRequest(Guid MenuItemId, int Quantity);

/// <summary>TotalCents is accepted so old or malicious clients do not fail to bind, and then ignored (AC-07).</summary>
public sealed record PlaceOrderRequest(
    Guid SlotId, string? CustomerFirstName, string? CustomerPhone, List<OrderLineRequest>? Lines, int? TotalCents = null);

public sealed record OrderLineDto(Guid MenuItemId, string Name, int Quantity, int UnitPriceCents);

public sealed record PlacedOrderDto(
    Guid Id, string Code, OrderStatus Status, DateTime SlotStartUtc, int TotalCents, List<OrderLineDto> Lines);

/// <summary>The public status view. Deliberately has no phone number (AC-11).</summary>
public sealed record OrderStatusDto(string Code, string FirstName, OrderStatus Status, DateTime SlotStartUtc);

public sealed record StaffOrderDto(
    Guid Id, string Code, OrderStatus Status, int Version, Guid SlotId, DateTime SlotStartUtc,
    string CustomerFirstName, string CustomerPhone, int TotalCents, List<OrderLineDto> Lines, DateTime CreatedUtc);

public abstract record PlaceOrderResult
{
    public sealed record Created(int StatusCode, string Body, string Location, bool Replayed) : PlaceOrderResult;
    public sealed record Failed(IResult Problem) : PlaceOrderResult;
}

public sealed class OrderService(
    AppDbContext db, SlotService slots, TimeProvider clock, BoardNotifier board, ILogger<OrderService> logger)
{
    public const int MaxQuantity = 20;
    public const int MaxLines = 30;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static string HashRequest(PlaceOrderRequest r)
    {
        // Hash the parsed request, not the raw bytes, so whitespace or property order does not count as "different".
        var canonical = JsonSerializer.Serialize(new
        {
            r.SlotId,
            FirstName = r.CustomerFirstName?.Trim(),
            Phone = r.CustomerPhone?.Trim(),
            Lines = r.Lines?.Select(l => new { l.MenuItemId, l.Quantity }),
            r.TotalCents,
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public async Task<PlaceOrderResult> PlaceAsync(Shop shop, string idempotencyKey, PlaceOrderRequest request, CancellationToken ct)
    {
        var hash = HashRequest(request);

        // Fast path: a retry of a request that already succeeded.
        if (await ReplayAsync(idempotencyKey, hash, ct) is { } replay) return replay;

        var errors = Validate(request);
        if (errors.Count > 0) return new PlaceOrderResult.Failed(Problems.Validation(errors));

        var lines = request.Lines!;
        var ids = lines.Select(l => l.MenuItemId).ToList();
        var items = await db.MenuItems.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var unknown = ids.Where(id => !items.ContainsKey(id)).ToList();
        if (unknown.Count > 0)
            return new PlaceOrderResult.Failed(Problems.Validation("lines", $"Unknown menu item: {string.Join(", ", unknown)}."));
        var unavailable = items.Values.Where(i => !i.IsAvailable).Select(i => i.Name).ToList();
        if (unavailable.Count > 0)
            return new PlaceOrderResult.Failed(Problems.Create(409, ErrorCodes.ItemUnavailable,
                "An item in the order is not available.", string.Join(", ", unavailable),
                new Dictionary<string, object?> { ["items"] = items.Values.Where(i => !i.IsAvailable).Select(i => i.Id) }));

        var slot = await db.PickupSlots.AsNoTracking().SingleOrDefaultAsync(s => s.Id == request.SlotId, ct);
        if (slot is null) return new PlaceOrderResult.Failed(Problems.Validation("slotId", "Unknown pickup slot."));
        if (!slots.IsOpenForOrders(slot))
            return new PlaceOrderResult.Failed(Problems.Create(409, ErrorCodes.SlotClosed,
                "That pickup time is too soon or has passed. Choose a later one."));

        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // 1. Claim the idempotency key first. A concurrent request with the same key blocks on this insert until
        //    the first one commits, then fails with a unique violation and replays the stored response.
        var record = new IdempotencyRecord { ShopId = shop.Id, Key = idempotencyKey, RequestHash = hash, CreatedUtc = now };
        db.IdempotencyRecords.Add(record);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await ReplayAsync(idempotencyKey, hash, ct)
                   ?? new PlaceOrderResult.Failed(Problems.Create(409, ErrorCodes.IdempotencyKeyReused,
                       "A request with this Idempotency-Key is still being processed. Retry shortly."));
        }

        // 2. Take a place in the slot with one conditional update. Postgres locks the row, so concurrent orders
        //    queue on it and each re-checks Booked < Capacity after the one before commits. No oversell (AC-08).
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "PickupSlots" SET "Booked" = "Booked" + 1
            WHERE "Id" = {slot.Id} AND "ShopId" = {shop.Id} AND "Booked" < "Capacity"
            """, ct);
        if (claimed == 0)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return new PlaceOrderResult.Failed(Problems.Create(409, ErrorCodes.SlotFull,
                "That pickup time has just filled up. Choose another one."));
        }

        // 3. Price on the server from current prices (AC-07).
        var order = new Order
        {
            Id = Guid.NewGuid(),
            ShopId = shop.Id,
            SlotId = slot.Id,
            Code = await NewCodeAsync(ct),
            CustomerFirstName = request.CustomerFirstName!.Trim(),
            CustomerPhone = request.CustomerPhone!.Trim(),
            CreatedUtc = now,
            UpdatedUtc = now,
            Lines = lines.Select(l => new OrderLine
            {
                MenuItemId = l.MenuItemId,
                Name = items[l.MenuItemId].Name,
                Quantity = l.Quantity,
                UnitPriceCents = items[l.MenuItemId].PriceCents,
            }).ToList(),
        };
        order.TotalCents = order.Lines.Sum(l => l.UnitPriceCents * l.Quantity);
        db.Orders.Add(order);

        var dto = ToPlacedDto(order, slot.StartUtc);
        var body = JsonSerializer.Serialize(dto, Json);
        var location = $"/api/shops/{shop.Slug}/orders/{order.Code}";
        record.StatusCode = StatusCodes.Status201Created;
        record.ResponseBody = body;
        record.Location = location;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        logger.LogInformation("Order {OrderCode} placed for slot {SlotStartUtc} in shop {ShopSlug}", order.Code, slot.StartUtc, shop.Slug);
        await board.OrderCreatedAsync(shop.Id, ToStaffDto(order, slot.StartUtc));
        return new PlaceOrderResult.Created(StatusCodes.Status201Created, body, location, Replayed: false);
    }

    private async Task<PlaceOrderResult?> ReplayAsync(string key, string hash, CancellationToken ct)
    {
        var existing = await db.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r => r.Key == key, ct);
        if (existing is null) return null;
        if (existing.RequestHash != hash)
            return new PlaceOrderResult.Failed(Problems.Create(422, ErrorCodes.IdempotencyKeyReused,
                "This Idempotency-Key was already used for a different order."));
        return new PlaceOrderResult.Created(existing.StatusCode, existing.ResponseBody!, existing.Location!, Replayed: true);
    }

    private async Task<string> NewCodeAsync(CancellationToken ct)
    {
        // 31^6 is about 887 million codes per shop, so a clash is rare; check rather than catch, because a failed
        // statement would abort the surrounding Postgres transaction.
        while (true)
        {
            var code = OrderCode.New();
            if (!await db.Orders.AnyAsync(o => o.Code == code, ct)) return code;
        }
    }

    private static Dictionary<string, string[]> Validate(PlaceOrderRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        if (r.SlotId == Guid.Empty) errors["slotId"] = ["Choose a pickup time."];
        var name = r.CustomerFirstName?.Trim() ?? "";
        if (name.Length is < 1 or > 40) errors["customerFirstName"] = ["Enter a first name of 1 to 40 characters."];
        var phone = r.CustomerPhone?.Trim() ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(phone, @"^\+?[0-9 ]{7,19}$"))
            errors["customerPhone"] = ["Enter a phone number of 7 to 15 digits."];
        if (r.Lines is null || r.Lines.Count == 0)
            errors["lines"] = ["An order needs at least one item."];
        else if (r.Lines.Count > MaxLines)
            errors["lines"] = [$"An order can have at most {MaxLines} lines."];
        else
        {
            if (r.Lines.Any(l => l.Quantity is < 1 or > MaxQuantity))
                errors["lines.quantity"] = [$"Each quantity must be from 1 to {MaxQuantity}."];
            if (r.Lines.Select(l => l.MenuItemId).Distinct().Count() != r.Lines.Count)
                errors["lines.menuItemId"] = ["Each item may appear on one line only."];
        }
        return errors;
    }

    public static PlacedOrderDto ToPlacedDto(Order o, DateTime slotStartUtc) =>
        new(o.Id, o.Code, o.Status, slotStartUtc, o.TotalCents, o.Lines.Select(ToLineDto).ToList());

    public static StaffOrderDto ToStaffDto(Order o, DateTime slotStartUtc) =>
        new(o.Id, o.Code, o.Status, o.Version, o.SlotId, slotStartUtc, o.CustomerFirstName, o.CustomerPhone,
            o.TotalCents, o.Lines.Select(ToLineDto).ToList(), o.CreatedUtc);

    private static OrderLineDto ToLineDto(OrderLine l) => new(l.MenuItemId, l.Name, l.Quantity, l.UnitPriceCents);
}
