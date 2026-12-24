namespace CafePreorder.Api.Domain;

/// <summary>Marks an entity that belongs to one shop. Every such entity gets a global query filter on ShopId.</summary>
public interface IShopScoped
{
    Guid ShopId { get; }
}

/// <summary>A tenant. Not shop-scoped itself: it is the thing other rows are scoped to.</summary>
public class Shop
{
    public Guid Id { get; set; }
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public string TimeZoneId { get; set; } = "Pacific/Auckland";
    public TimeOnly OpensAt { get; set; }
    public TimeOnly ClosesAt { get; set; }
    public int SlotMinutes { get; set; } = 15;
    public int SlotCapacity { get; set; } = 4;
}

public class MenuItem : IShopScoped
{
    public Guid Id { get; set; }
    public Guid ShopId { get; set; }
    public string Name { get; set; } = "";
    public int PriceCents { get; set; }
    public bool IsAvailable { get; set; } = true;
}

public class PickupSlot : IShopScoped
{
    public Guid Id { get; set; }
    public Guid ShopId { get; set; }
    public DateTime StartUtc { get; set; }
    /// <summary>The shop-local calendar date the slot belongs to.</summary>
    public DateOnly LocalDate { get; set; }
    public int Capacity { get; set; }
    public int Booked { get; set; }
}

public class StaffUser : IShopScoped
{
    public Guid Id { get; set; }
    public Guid ShopId { get; set; }
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public class IdempotencyRecord : IShopScoped
{
    public Guid ShopId { get; set; }
    public string Key { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public int StatusCode { get; set; }
    public string? ResponseBody { get; set; }
    public string? Location { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public class OutboxMessage : IShopScoped
{
    public Guid Id { get; set; }
    public Guid ShopId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public DateTime CreatedUtc { get; set; }
    public DateTime? ProcessedUtc { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

/// <summary>One row per notification actually handed to the channel. The primary key is the outbox message id.</summary>
public class SentNotification : IShopScoped
{
    public Guid MessageId { get; set; }
    public Guid ShopId { get; set; }
    public Guid OrderId { get; set; }
    public string Channel { get; set; } = "";
    public DateTime SentUtc { get; set; }
}
