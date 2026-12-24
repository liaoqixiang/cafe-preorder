using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Features;
using CafePreorder.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Support;

public sealed record TestShop(Shop Shop, List<MenuItem> Items, string StaffEmail)
{
    public string Slug => Shop.Slug;
    public Guid Id => Shop.Id;
    public MenuItem Item(string name) => Items.Single(i => i.Name == name);
}

public static class TestData
{
    public const string StaffPassword = "correct horse battery";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Creates a shop with a unique slug, a small menu and one staff user. Open 07:00 to 15:00 Auckland.</summary>
    public static async Task<TestShop> CreateShopAsync(this ApiFactory factory, int slotCapacity = 4,
        string timeZone = "Pacific/Auckland", TimeOnly? opens = null, TimeOnly? closes = null, int slotMinutes = 15)
    {
        var shop = new Shop
        {
            Id = Guid.NewGuid(),
            Slug = "shop-" + Guid.NewGuid().ToString("N")[..10],
            Name = "Test shop",
            TimeZoneId = timeZone,
            OpensAt = opens ?? new TimeOnly(7, 0),
            ClosesAt = closes ?? new TimeOnly(15, 0),
            SlotMinutes = slotMinutes,
            SlotCapacity = slotCapacity,
        };
        var items = new List<MenuItem>
        {
            new() { Id = Guid.NewGuid(), ShopId = shop.Id, Name = "Flat white", PriceCents = 550 },
            new() { Id = Guid.NewGuid(), ShopId = shop.Id, Name = "Scone", PriceCents = 650 },
            new() { Id = Guid.NewGuid(), ShopId = shop.Id, Name = "Sold out pie", PriceCents = 850, IsAvailable = false },
        };
        var email = $"staff@{shop.Slug}.test";
        await factory.WithDbAsync(async db =>
        {
            db.Shops.Add(shop);
            db.MenuItems.AddRange(items);
            db.StaffUsers.Add(new StaffUser
            {
                Id = Guid.NewGuid(), ShopId = shop.Id, Email = email, DisplayName = "Staff",
                PasswordHash = PasswordHashing.Hash(StaffPassword),
            });
            await db.SaveChangesAsync();
        });
        return new TestShop(shop, items, email);
    }

    /// <summary>Runs code against the database as the given shop, through the same filters the API uses.</summary>
    public static async Task WithDbAsync(this ApiFactory factory, Func<AppDbContext, Task> work, Guid? asShop = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        if (asShop is { } id) scope.ServiceProvider.GetRequiredService<TenantContext>().Set(id);
        await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public static async Task<T> WithDbAsync<T>(this ApiFactory factory, Func<AppDbContext, Task<T>> work, Guid? asShop = null)
    {
        T result = default!;
        await factory.WithDbAsync(async db => { result = await work(db); }, asShop);
        return result;
    }

    public static async Task<List<SlotDto>> GetSlotsAsync(this HttpClient client, TestShop shop)
    {
        var body = await client.GetFromJsonAsync<SlotsDto>($"/api/shops/{shop.Slug}/slots", Json);
        return body!.Slots;
    }

    public static async Task<SlotDto> FirstSlotAsync(this HttpClient client, TestShop shop) =>
        (await client.GetSlotsAsync(shop)).First();

    public static object OrderBody(Guid slotId, params (MenuItem Item, int Qty)[] lines) => new
    {
        slotId,
        customerFirstName = "Mere",
        customerPhone = "021 555 0101",
        lines = lines.Select(l => new { menuItemId = l.Item.Id, quantity = l.Qty }),
    };

    public static Task<HttpResponseMessage> PlaceOrderAsync(this HttpClient client, TestShop shop, object body, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/shops/{shop.Slug}/orders")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    public static async Task<PlacedOrderDto> PlaceOkAsync(this HttpClient client, TestShop shop, Guid? slotId = null)
    {
        var slot = slotId ?? (await client.GetSlotsAsync(shop)).First(s => s.Remaining > 0).Id;
        var response = await client.PlaceOrderAsync(shop, OrderBody(slot, (shop.Item("Flat white"), 1)));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PlacedOrderDto>(Json))!;
    }

    public static async Task<HttpClient> StaffClientAsync(this ApiFactory factory, TestShop shop)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new { shopSlug = shop.Slug, email = shop.StaffEmail, password = StaffPassword });
        response.EnsureSuccessStatusCode();
        return client;
    }

    public static Task<HttpResponseMessage> ChangeStatusAsync(this HttpClient staff, Guid orderId, OrderStatus status, int version) =>
        staff.PostAsJsonAsync($"/api/staff/orders/{orderId}/status", new { status = status.ToString(), version });

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpResponseMessage, StrongBox<JsonElement>> Parsed = new();

    /// <summary>The Problem Details body. Parsed once and remembered, so a test can ask for it more than once.</summary>
    public static async Task<JsonElement> ProblemAsync(this HttpResponseMessage response)
    {
        if (Parsed.TryGetValue(response, out var cached)) return cached.Value;
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Parsed.AddOrUpdate(response, new StrongBox<JsonElement>(json));
        return json;
    }

    public static async Task AssertProblemAsync(this HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var problem = await response.ProblemAsync();
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }
}
