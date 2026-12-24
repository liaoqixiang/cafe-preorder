namespace CafePreorder.Api.Domain;

public enum OrderStatus
{
    Placed,
    Accepted,
    Ready,
    Collected,
    Cancelled,
}

public class Order : IShopScoped
{
    public Guid Id { get; set; }
    public Guid ShopId { get; set; }
    public Guid SlotId { get; set; }
    public string Code { get; set; } = "";
    public string CustomerFirstName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public OrderStatus Status { get; set; } = OrderStatus.Placed;

    /// <summary>Incremented on every change. Used as the optimistic concurrency token.</summary>
    public int Version { get; set; } = 1;

    public int TotalCents { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public List<OrderLine> Lines { get; set; } = [];

    private static readonly Dictionary<OrderStatus, OrderStatus[]> Allowed = new()
    {
        [OrderStatus.Placed] = [OrderStatus.Accepted, OrderStatus.Cancelled],
        [OrderStatus.Accepted] = [OrderStatus.Ready, OrderStatus.Cancelled],
        [OrderStatus.Ready] = [OrderStatus.Collected],
        [OrderStatus.Collected] = [],
        [OrderStatus.Cancelled] = [],
    };

    public static bool CanMove(OrderStatus from, OrderStatus to) => Allowed[from].Contains(to);

    public void MoveTo(OrderStatus next, DateTime nowUtc)
    {
        if (!CanMove(Status, next))
            throw new InvalidOperationException($"Cannot move an order from {Status} to {next}.");
        Status = next;
        Version++;
        UpdatedUtc = nowUtc;
    }
}

/// <summary>An order line keeps the name and unit price at the time of ordering.</summary>
public class OrderLine
{
    public Guid MenuItemId { get; set; }
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    public int UnitPriceCents { get; set; }
}

public static class OrderCode
{
    /// <summary>No 0, O, 1, I or L, so a code read out loud or off a screen is not misread.</summary>
    public const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    public const int Length = 6;

    public static string New()
    {
        Span<char> chars = stackalloc char[Length];
        for (var i = 0; i < Length; i++)
            chars[i] = Alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }
}
