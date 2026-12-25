using System.Linq.Expressions;
using CafePreorder.Api.Domain;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CafePreorder.Api.Data;

/// <summary>Holds the shop the current request acts for. Set once per request, by slug or from the staff cookie.</summary>
public sealed class TenantContext
{
    public Guid? ShopId { get; private set; }

    public void Set(Guid shopId)
    {
        if (ShopId is { } existing && existing != shopId)
            throw new InvalidOperationException("The tenant for this request is already set to a different shop.");
        ShopId = shopId;
    }
}

public class AppDbContext(DbContextOptions<AppDbContext> options, TenantContext tenant) : DbContext(options), IDataProtectionKeyContext
{
    /// <summary>Read by every query filter. With no tenant set it is Guid.Empty, which matches no row.</summary>
    public Guid CurrentShopId => tenant.ShopId ?? Guid.Empty;

    public DbSet<Shop> Shops => Set<Shop>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<PickupSlot> PickupSlots => Set<PickupSlot>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<SentNotification> SentNotifications => Set<SentNotification>();

    /// <summary>The key ring that encrypts staff cookies. Not shop-scoped: one ring for the whole app.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Shop>(e =>
        {
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Slug).HasMaxLength(60);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.TimeZoneId).HasMaxLength(60);
        });

        b.Entity<MenuItem>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasIndex(x => x.ShopId);
            e.ToTable(t => t.HasCheckConstraint("CK_MenuItems_Price", "\"PriceCents\" >= 0"));
        });

        b.Entity<PickupSlot>(e =>
        {
            e.HasIndex(x => new { x.ShopId, x.StartUtc }).IsUnique();
            e.HasIndex(x => new { x.ShopId, x.LocalDate });
            // The database refuses an oversold slot even if application code is wrong.
            e.ToTable(t => t.HasCheckConstraint("CK_PickupSlots_Booked", "\"Booked\" >= 0 AND \"Booked\" <= \"Capacity\""));
        });

        b.Entity<Order>(e =>
        {
            e.HasIndex(x => new { x.ShopId, x.Code }).IsUnique();
            e.HasIndex(x => new { x.ShopId, x.SlotId });
            e.Property(x => x.Code).HasMaxLength(OrderCode.Length);
            e.Property(x => x.CustomerFirstName).HasMaxLength(40);
            e.Property(x => x.CustomerPhone).HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<PickupSlot>().WithMany().HasForeignKey(x => x.SlotId).OnDelete(DeleteBehavior.Restrict);
            e.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("OrderLines");
                l.WithOwner().HasForeignKey("OrderId");
                l.Property<int>("Id");
                l.HasKey("Id");
                l.Property(x => x.Name).HasMaxLength(120);
            });
        });

        b.Entity<StaffUser>(e =>
        {
            e.HasIndex(x => new { x.ShopId, x.Email }).IsUnique();
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.DisplayName).HasMaxLength(80);
        });

        b.Entity<IdempotencyRecord>(e =>
        {
            e.HasKey(x => new { x.ShopId, x.Key });
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.RequestHash).HasMaxLength(64);
            e.HasIndex(x => x.CreatedUtc);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.Property(x => x.Type).HasMaxLength(60);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.HasIndex(x => x.CreatedUtc).HasFilter("\"ProcessedUtc\" IS NULL");
        });

        b.Entity<SentNotification>(e =>
        {
            e.HasKey(x => x.MessageId);
            e.Property(x => x.Channel).HasMaxLength(30);
        });

        foreach (var entity in b.Model.GetEntityTypes())
        {
            if (typeof(IShopScoped).IsAssignableFrom(entity.ClrType) && !entity.IsOwned())
            {
                var method = typeof(AppDbContext)
                    .GetMethod(nameof(ApplyShopFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .MakeGenericMethod(entity.ClrType);
                method.Invoke(this, [b]);
            }
        }
    }

    private void ApplyShopFilter<T>(ModelBuilder b) where T : class, IShopScoped
    {
        Expression<Func<T, bool>> filter = e => e.ShopId == CurrentShopId;
        b.Entity<T>().HasQueryFilter(filter);
    }
}
