using System.Net.Http.Json;
using Api.Tests.Support;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class TenancyTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-01
    [Fact]
    public async Task Tenancy_StaffCannotReadOtherShopsOrder()
    {
        var shopA = await Factory.CreateShopAsync();
        var shopB = await Factory.CreateShopAsync();
        var orderOfB = await Client.PlaceOkAsync(shopB);
        var staffA = await Factory.StaffClientAsync(shopA);

        // Changing B's order as A's staff: 404, exactly as for an id that does not exist. Never 403.
        var change = await staffA.ChangeStatusAsync(orderOfB.Id, OrderStatus.Accepted, 1);
        await change.AssertProblemAsync(404, "not_found");
        var missing = await staffA.ChangeStatusAsync(Guid.NewGuid(), OrderStatus.Accepted, 1);
        await missing.AssertProblemAsync(404, "not_found");
        Assert.Equal((await change.ProblemAsync()).GetProperty("title").GetString(),
                     (await missing.ProblemAsync()).GetProperty("title").GetString());

        // A's order list does not contain B's order.
        var listA = await staffA.GetFromJsonAsync<List<StaffOrderDto>>("/api/staff/orders?date=2027-03-11", TestData.Json);
        Assert.DoesNotContain(listA!, o => o.Id == orderOfB.Id);

        // B's order is untouched.
        var status = await Factory.WithDbAsync(db => db.Orders.SingleAsync(o => o.Id == orderOfB.Id), shopB.Id);
        Assert.Equal(OrderStatus.Placed, status.Status);

        // And B's order code under A's slug is also not found.
        var lookup = await Client.GetAsync($"/api/shops/{shopA.Slug}/orders/{orderOfB.Code}");
        await lookup.AssertProblemAsync(404, "not_found");
    }

    // AC-02
    [Fact]
    public async Task Tenancy_AllShopScopedEntitiesHaveQueryFilter()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<AppDbContext>().Model;

        // Shop-scoped means "has a ShopId", whether or not someone remembered to mark it IShopScoped.
        var scoped = model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty(nameof(IShopScoped.ShopId)) is not null)
            .ToList();

        Assert.NotEmpty(scoped);
        Assert.All(scoped, e =>
        {
            Assert.True(typeof(IShopScoped).IsAssignableFrom(e.ClrType), $"{e.ClrType.Name} has ShopId but is not IShopScoped.");
            var filters = e.GetDeclaredQueryFilters();
            Assert.True(filters.Count > 0, $"{e.ClrType.Name} has no global query filter.");
            Assert.Contains(filters, f => f.Expression!.ToString().Contains(nameof(AppDbContext.CurrentShopId)));
        });
    }
}

public sealed class MenuAndSlotTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-03
    [Fact]
    public async Task Menu_ReturnsOnlyAvailableItems()
    {
        var shop = await Factory.CreateShopAsync();
        var other = await Factory.CreateShopAsync();

        var menu = await Client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/shops/{shop.Slug}/menu");
        var items = menu.GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(["Flat white", "Scone"], items.Select(i => i.GetProperty("name").GetString()).Order());
        Assert.DoesNotContain(items, i => other.Items.Any(o => o.Id == i.GetProperty("id").GetGuid()));
        var price = items.Single(i => i.GetProperty("name").GetString() == "Flat white").GetProperty("priceCents");
        Assert.Equal(System.Text.Json.JsonValueKind.Number, price.ValueKind);
        Assert.True(price.TryGetInt32(out var cents));
        Assert.Equal(550, cents);
        Assert.Equal("550", price.GetRawText()); // integer cents, never 5.5
    }

    // AC-04
    [Fact]
    public async Task Slots_ExcludePastAndInsideLeadTime()
    {
        var shop = await Factory.CreateShopAsync(slotCapacity: 3);
        // 08:05 local. 08:00 has passed; 08:15 starts in exactly 10 minutes, which is the lead time and still allowed;
        // so the first slot offered is 08:15.
        Factory.Clock.SetAuckland(new DateTime(2027, 3, 11, 8, 5, 0));

        var slots = await Client.GetSlotsAsync(shop);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");
        DateTime Local(SlotDto s) => TimeZoneInfo.ConvertTimeFromUtc(s.StartUtc, zone);

        Assert.Equal(new DateTime(2027, 3, 11, 8, 15, 0), Local(slots[0]));
        Assert.Equal(new DateTime(2027, 3, 11, 14, 45, 0), Local(slots[^1]));
        Assert.All(slots, s => Assert.Equal(3, s.Remaining));

        // One minute later 08:15 is inside the lead time and disappears.
        Factory.Clock.Advance(TimeSpan.FromMinutes(1));
        slots = await Client.GetSlotsAsync(shop);
        Assert.Equal(new DateTime(2027, 3, 11, 8, 30, 0), Local(slots[0]));

        // Remaining capacity goes down as orders are placed.
        await Client.PlaceOkAsync(shop, slots[0].Id);
        slots = await Client.GetSlotsAsync(shop);
        Assert.Equal(2, slots[0].Remaining);

        // Placing an order uses the same boundary: exactly 10 minutes before 08:30 is allowed, one second later is not.
        Factory.Clock.SetAuckland(new DateTime(2027, 3, 11, 8, 20, 0));
        Assert.Equal(System.Net.HttpStatusCode.Created,
            (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slots[0].Id, (shop.Item("Scone"), 1)))).StatusCode);
        Factory.Clock.SetAuckland(new DateTime(2027, 3, 11, 8, 20, 1));
        var late = await Client.PlaceOrderAsync(shop, TestData.OrderBody(slots[0].Id, (shop.Item("Scone"), 1)));
        await late.AssertProblemAsync(409, "slot_closed");
    }

    // AC-05
    [Fact]
    public async Task Slots_CorrectAcrossDaylightSavingChange()
    {
        var shop = await Factory.CreateShopAsync(opens: new TimeOnly(1, 0), closes: new TimeOnly(4, 0), slotMinutes: 60);

        // Clocks go forward at 02:00 NZST on Sunday 26 September 2027: 02:00 to 02:59 does not exist.
        Factory.Clock.SetAuckland(new DateTime(2027, 9, 26, 0, 0, 0));
        var spring = await Client.GetSlotsAsync(shop);
        Assert.Equal(
            [new DateTime(2027, 9, 25, 13, 0, 0, DateTimeKind.Utc),  // 01:00 NZST (+12)
             new DateTime(2027, 9, 25, 14, 0, 0, DateTimeKind.Utc)], // 03:00 NZDT (+13)
            spring.Select(s => s.StartUtc));

        // Clocks go back at 03:00 NZDT on Sunday 4 April 2027: 02:00 to 02:59 happens twice.
        Factory.Clock.SetAuckland(new DateTime(2027, 4, 4, 0, 0, 0));
        var autumn = await Client.GetSlotsAsync(shop);
        Assert.Equal(
            [new DateTime(2027, 4, 3, 12, 0, 0, DateTimeKind.Utc),   // 01:00 NZDT (+13)
             new DateTime(2027, 4, 3, 14, 0, 0, DateTimeKind.Utc),   // 02:00 taken as NZST (+12)
             new DateTime(2027, 4, 3, 15, 0, 0, DateTimeKind.Utc)],  // 03:00 NZST (+12)
            autumn.Select(s => s.StartUtc));

        // A normal cafe morning either side of the change keeps its local times.
        var cafe = await Factory.CreateShopAsync(opens: new TimeOnly(7, 0), closes: new TimeOnly(8, 0), slotMinutes: 30);
        foreach (var day in new[] { new DateTime(2027, 9, 25), new DateTime(2027, 9, 26), new DateTime(2027, 4, 4) })
        {
            Factory.Clock.SetAuckland(day);
            var slots = await Client.GetSlotsAsync(cafe);
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");
            Assert.Equal([new TimeOnly(7, 0), new TimeOnly(7, 30)],
                slots.Select(s => TimeOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(s.StartUtc, zone))));
        }
    }
}
