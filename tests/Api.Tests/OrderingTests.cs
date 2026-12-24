using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Tests.Support;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Features;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

public sealed class OrderingTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-06
    [Fact]
    public async Task Order_RejectsInvalidLines()
    {
        var shop = await Factory.CreateShopAsync();
        var other = await Factory.CreateShopAsync();
        var slot = (await Client.FirstSlotAsync(shop)).Id;
        var flat = shop.Item("Flat white");

        await (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot))).AssertProblemAsync(422, "validation_failed");
        await (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (flat, 0)))).AssertProblemAsync(422, "validation_failed");
        await (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (flat, 21)))).AssertProblemAsync(422, "validation_failed");
        await (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (flat, 1), (flat, 2)))).AssertProblemAsync(422, "validation_failed");
        // Another shop's item looks exactly like an item that does not exist.
        await (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (other.Item("Flat white"), 1)))).AssertProblemAsync(422, "validation_failed");
        await (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (shop.Item("Sold out pie"), 1)))).AssertProblemAsync(409, "item_unavailable");
        await (await Client.PlaceOrderAsync(shop, new { slotId = slot, customerFirstName = "", customerPhone = "x",
            lines = new[] { new { menuItemId = flat.Id, quantity = 1 } } })).AssertProblemAsync(422, "validation_failed");

        // Limits are inclusive: 1 and 20 are fine.
        Assert.Equal(HttpStatusCode.Created, (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (flat, 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (flat, 20)))).StatusCode);

        // Nothing invalid was stored, and the slot only counts the two good orders.
        var (orders, booked) = await Factory.WithDbAsync(async db =>
            (await db.Orders.CountAsync(), await db.PickupSlots.Where(s => s.Id == slot).Select(s => s.Booked).SingleAsync()), shop.Id);
        Assert.Equal(2, orders);
        Assert.Equal(2, booked);
    }

    // AC-07
    [Fact]
    public async Task Order_TotalIsComputedServerSide()
    {
        var shop = await Factory.CreateShopAsync();
        var slot = (await Client.FirstSlotAsync(shop)).Id;
        var body = new
        {
            slotId = slot, customerFirstName = "Mere", customerPhone = "021 555 0101", totalCents = 1,
            lines = new[] { new { menuItemId = shop.Item("Flat white").Id, quantity = 2 }, new { menuItemId = shop.Item("Scone").Id, quantity = 1 } },
        };

        var response = await Client.PlaceOrderAsync(shop, body);
        var placed = (await response.Content.ReadFromJsonAsync<PlacedOrderDto>(TestData.Json))!;

        Assert.Equal(2 * 550 + 650, placed.TotalCents);
        var stored = await Factory.WithDbAsync(db => db.Orders.SingleAsync(o => o.Id == placed.Id), shop.Id);
        Assert.Equal(1750, stored.TotalCents);

        // Prices are captured on the line. A later price change does not alter the order.
        await Factory.WithDbAsync(async db =>
        {
            await db.MenuItems.Where(m => m.Name == "Flat white").ExecuteUpdateAsync(u => u.SetProperty(m => m.PriceCents, 999));
        }, shop.Id);
        var after = await Factory.WithDbAsync(db => db.Orders.SingleAsync(o => o.Id == placed.Id), shop.Id);
        Assert.Equal(1750, after.TotalCents);
        Assert.Equal(550, after.Lines.Single(l => l.Name == "Flat white").UnitPriceCents);
    }

    // AC-08
    [Fact]
    public async Task Order_ConcurrentRequestsNeverOversellSlot()
    {
        var shop = await Factory.CreateShopAsync(slotCapacity: 5);
        var slot = (await Client.FirstSlotAsync(shop)).Id;
        for (var i = 0; i < 4; i++) await Client.PlaceOkAsync(shop, slot); // one place left

        // 20 genuinely parallel requests, each its own client and key, released together.
        using var start = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            var client = Factory.CreateClient();
            start.Wait();
            return await client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (shop.Item("Scone"), 1)));
        })).ToList();
        await Task.Delay(100);
        start.Set();
        var responses = await Task.WhenAll(tasks);

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        var rejected = responses.Where(r => r.StatusCode != HttpStatusCode.Created).ToList();
        Assert.Equal(19, rejected.Count);
        foreach (var r in rejected) await r.AssertProblemAsync(409, "slot_full");

        var (booked, capacity, orders) = await Factory.WithDbAsync(async db =>
        {
            var s = await db.PickupSlots.SingleAsync(x => x.Id == slot);
            return (s.Booked, s.Capacity, await db.Orders.CountAsync(o => o.SlotId == slot));
        }, shop.Id);
        Assert.Equal(5, booked);
        Assert.Equal(capacity, booked);
        Assert.Equal(5, orders);

        // The slot now shows as full rather than vanishing.
        Assert.Equal(0, (await Client.GetSlotsAsync(shop)).Single(s => s.Id == slot).Remaining);
    }

    // AC-09
    [Fact]
    public async Task Order_RepeatWithSameKeyCreatesOneOrder()
    {
        var shop = await Factory.CreateShopAsync();
        var slot = (await Client.FirstSlotAsync(shop)).Id;
        var body = TestData.OrderBody(slot, (shop.Item("Flat white"), 2));
        var key = Guid.NewGuid().ToString();

        var first = await Client.PlaceOrderAsync(shop, body, key);
        var retry = await Client.PlaceOrderAsync(shop, body, key);

        // A double tap: the same key sent concurrently.
        var tapKey = Guid.NewGuid().ToString();
        var taps = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Factory.CreateClient().PlaceOrderAsync(shop, body, tapKey)));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.Location, retry.Headers.Location);
        Assert.Equal("true", Assert.Single(retry.Headers.GetValues("Idempotent-Replayed")));

        Assert.All(taps, t => Assert.Equal(HttpStatusCode.Created, t.StatusCode));
        var tapBodies = await Task.WhenAll(taps.Select(t => t.Content.ReadAsStringAsync()));
        Assert.Single(tapBodies.Distinct());

        var (orders, booked) = await Factory.WithDbAsync(async db =>
            (await db.Orders.CountAsync(), await db.PickupSlots.Where(s => s.Id == slot).Select(s => s.Booked).SingleAsync()), shop.Id);
        Assert.Equal(2, orders);
        Assert.Equal(2, booked);
    }

    // AC-10
    [Fact]
    public async Task Order_SameKeyDifferentBodyRejected()
    {
        var shop = await Factory.CreateShopAsync();
        var slot = (await Client.FirstSlotAsync(shop)).Id;
        var key = Guid.NewGuid().ToString();

        var first = await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (shop.Item("Flat white"), 1)), key);
        var different = await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (shop.Item("Flat white"), 3)), key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        await different.AssertProblemAsync(422, "idempotency_key_reused");
        Assert.Equal(1, await Factory.WithDbAsync(db => db.Orders.CountAsync(), shop.Id));

        // Keys are per shop: the same key in another shop is a separate order.
        var other = await Factory.CreateShopAsync();
        var otherSlot = (await Client.FirstSlotAsync(other)).Id;
        var elsewhere = await Client.PlaceOrderAsync(other, TestData.OrderBody(otherSlot, (other.Item("Scone"), 1)), key);
        Assert.Equal(HttpStatusCode.Created, elsewhere.StatusCode);
    }

    // AC-11
    [Fact]
    public async Task Order_LookupDoesNotExposePhoneNumber()
    {
        var shop = await Factory.CreateShopAsync();
        var placed = await Client.PlaceOkAsync(shop);

        Assert.Equal(OrderCode.Length, placed.Code.Length);
        Assert.All(placed.Code, c => Assert.Contains(c, OrderCode.Alphabet));
        Assert.DoesNotContain(OrderCode.Alphabet, c => "0O1IL".Contains(c));
        // The generator itself never produces a look-alike.
        Assert.All(Enumerable.Range(0, 2000).SelectMany(_ => OrderCode.New()), c => Assert.DoesNotContain(c, "0O1IL"));

        var response = await Client.GetAsync($"/api/shops/{shop.Slug}/orders/{placed.Code}");
        var raw = await response.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(raw).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Mere", json.GetProperty("firstName").GetString());
        Assert.Equal("Placed", json.GetProperty("status").GetString());
        Assert.DoesNotContain("555", raw);
        Assert.DoesNotContain("phone", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["code", "firstName", "slotStartUtc", "status"], json.EnumerateObject().Select(p => p.Name).Order());

        // Lower-case input is accepted, so a code read off a screen still works.
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync($"/api/shops/{shop.Slug}/orders/{placed.Code.ToLowerInvariant()}")).StatusCode);
    }
}

public sealed class RateLimitTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-12
    [Fact]
    public async Task Order_RateLimited()
    {
        await using var limited = new ApiFactory(Fixture.ConnectionString,
            new Dictionary<string, string?> { ["RateLimiting:OrdersPerMinute"] = "3" });
        limited.Clock.SetAuckland(new DateTime(2027, 3, 11, 8, 0, 0));
        var shop = await limited.CreateShopAsync(slotCapacity: 10);
        var client = limited.CreateClient();
        var slot = (await client.FirstSlotAsync(shop)).Id;

        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage last = null!;
        for (var i = 0; i < 5; i++)
        {
            last = await client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (shop.Item("Scone"), 1)));
            statuses.Add(last.StatusCode);
        }

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Created,
                      HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
        await last.AssertProblemAsync(429, "rate_limited");
        var retryAfter = int.Parse(Assert.Single(last.Headers.GetValues("Retry-After")));
        Assert.InRange(retryAfter, 1, 60);

        // Reading the menu is not limited.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/shops/{shop.Slug}/menu")).StatusCode);
    }
}
