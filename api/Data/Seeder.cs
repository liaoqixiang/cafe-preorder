using CafePreorder.Api.Domain;
using CafePreorder.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CafePreorder.Api.Data;

/// <summary>
/// Seeds demo shops when Seed:Demo is true. Shops and menus are seeded, not edited in the app (out of scope).
/// The staff password comes from configuration (Seed:StaffPassword), never from the repository.
/// </summary>
public static class Seeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var password = config["Seed:StaffPassword"];
        if (string.IsNullOrWhiteSpace(password) || password.Length < 10)
            throw new InvalidOperationException("Seed:StaffPassword must be set (at least 10 characters) when Seed:Demo is true.");

        await AddShopAsync(db, logger, password, new Shop
        {
            Slug = "demo", Name = "Kōwhai Corner Cafe", TimeZoneId = "Pacific/Auckland",
            OpensAt = new TimeOnly(6, 30), ClosesAt = new TimeOnly(15, 0), SlotMinutes = 15, SlotCapacity = 4,
        }, [("Flat white", 550, true), ("Long black", 500, true), ("Chai latte", 600, true), ("Cheese scone", 650, true),
            ("Bacon and egg pie", 850, true), ("Ginger slice", 500, true), ("Hot chocolate", 550, false)], "staff@demo.test", "Aroha");

        await AddShopAsync(db, logger, password, new Shop
        {
            Slug = "harbour", Name = "Harbour Street Espresso", TimeZoneId = "Pacific/Auckland",
            OpensAt = new TimeOnly(7, 0), ClosesAt = new TimeOnly(14, 0), SlotMinutes = 10, SlotCapacity = 3,
        }, [("Espresso", 450, true), ("Cappuccino", 560, true), ("Almond croissant", 700, true)], "staff@harbour.test", "Sam");

        if (config.GetValue("Seed:E2E", false))
        {
            // Open all day with small slots, so end-to-end tests have slots at any hour and can fill one quickly.
            await AddShopAsync(db, logger, password, new Shop
            {
                Slug = "e2e", Name = "Test Kitchen", TimeZoneId = "Pacific/Auckland",
                OpensAt = new TimeOnly(0, 0), ClosesAt = new TimeOnly(23, 55), SlotMinutes = 5, SlotCapacity = 2,
            }, [("Flat white", 550, true), ("Muffin", 450, true), ("Sold-out special", 900, false)], "staff@e2e.test", "Tester");
        }
    }

    private static async Task AddShopAsync(AppDbContext db, ILogger logger, string password, Shop shop,
        (string Name, int Price, bool Available)[] menu, string staffEmail, string staffName)
    {
        if (await db.Shops.AnyAsync(s => s.Slug == shop.Slug)) return;
        shop.Id = Guid.NewGuid();
        db.Shops.Add(shop);
        foreach (var (name, price, available) in menu)
            db.MenuItems.Add(new MenuItem { Id = Guid.NewGuid(), ShopId = shop.Id, Name = name, PriceCents = price, IsAvailable = available });
        db.StaffUsers.Add(new StaffUser
        {
            Id = Guid.NewGuid(), ShopId = shop.Id, Email = staffEmail, DisplayName = staffName,
            PasswordHash = PasswordHashing.Hash(password),
        });
        await db.SaveChangesAsync();
        logger.LogInformation("Seeded shop {Slug}", shop.Slug);
    }
}
