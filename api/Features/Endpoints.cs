using System.Globalization;
using System.Security.Claims;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace CafePreorder.Api.Features;

public sealed record ShopDto(string Slug, string Name, string TimeZone);
public sealed record MenuItemDto(Guid Id, string Name, int PriceCents);
public sealed record MenuDto(ShopDto Shop, List<MenuItemDto> Items);
public sealed record SlotsDto(ShopDto Shop, DateOnly Date, List<SlotDto> Slots);
public sealed record LoginRequest(string? ShopSlug, string? Email, string? Password);
public sealed record StaffMeDto(string DisplayName, string Email, ShopDto Shop);

public static class Endpoints
{
    public const string OrdersRateLimit = "orders";
    public const string LoginRateLimit = "login";
    public const string IdempotencyHeader = "Idempotency-Key";

    public static void MapApi(this WebApplication app)
    {
        var shops = app.MapGroup("/api/shops/{slug}").AddEndpointFilter(Tenancy.ResolveBySlug);

        shops.MapGet("/menu", async (HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var shop = http.CurrentShop();
            var items = await db.MenuItems.AsNoTracking()
                .Where(m => m.IsAvailable)
                .OrderBy(m => m.Name)
                .Select(m => new MenuItemDto(m.Id, m.Name, m.PriceCents))
                .ToListAsync(ct);
            return Results.Ok(new MenuDto(ToDto(shop), items));
        });

        shops.MapGet("/slots", async (HttpContext http, SlotService slots, CancellationToken ct) =>
        {
            var shop = http.CurrentShop();
            var list = await slots.UpcomingTodayAsync(shop, ct);
            return Results.Ok(new SlotsDto(ToDto(shop), slots.TodayFor(shop), list));
        });

        shops.MapPost("/orders", async (HttpContext http, PlaceOrderRequest request, OrderService orders, CancellationToken ct) =>
        {
            var key = http.Request.Headers[IdempotencyHeader].ToString();
            if (key.Length is < 8 or > 100)
                return Problems.Create(400, ErrorCodes.ValidationFailed,
                    $"Send an {IdempotencyHeader} header of 8 to 100 characters, generated once per order.");

            return await orders.PlaceAsync(http.CurrentShop(), key, request, ct) switch
            {
                PlaceOrderResult.Created c => new StoredJsonResult(c.StatusCode, c.Body, c.Location, c.Replayed),
                PlaceOrderResult.Failed f => f.Problem,
                _ => throw new InvalidOperationException(),
            };
        }).RequireRateLimiting(OrdersRateLimit);

        shops.MapGet("/orders/{code}", async (string code, AppDbContext db, CancellationToken ct) =>
        {
            var found = await (from o in db.Orders.AsNoTracking()
                               join s in db.PickupSlots.AsNoTracking() on o.SlotId equals s.Id
                               where o.Code == code.ToUpperInvariant()
                               select new OrderStatusDto(o.Code, o.CustomerFirstName, o.Status, s.StartUtc))
                .SingleOrDefaultAsync(ct);
            return found is null ? Problems.NotFound("Order") : Results.Ok(found);
        });

        var auth = app.MapGroup("/api/auth");

        auth.MapPost("/login", async (HttpContext http, LoginRequest request, AppDbContext db, TenantContext tenant, CancellationToken ct) =>
        {
            var invalid = Problems.Create(401, ErrorCodes.InvalidCredentials, "The shop, email or password is not right.");
            var shop = await db.Shops.AsNoTracking().SingleOrDefaultAsync(s => s.Slug == (request.ShopSlug ?? ""), ct);
            StaffUser? user = null;
            if (shop is not null)
            {
                tenant.Set(shop.Id);
                var email = (request.Email ?? "").Trim().ToLowerInvariant();
                user = await db.StaffUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Email == email, ct);
            }
            // Always pay for one hash check, so an unknown shop or email answers as slowly as a wrong password.
            var passwordOk = PasswordHashing.Verify(request.Password ?? "", user?.PasswordHash ?? PasswordHashing.Dummy);
            if (shop is null || user is null || !passwordOk) return invalid;

            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.DisplayName),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(Claims.ShopId, shop.Id.ToString()),
            ], CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.Ok(new StaffMeDto(user.DisplayName, user.Email, ToDto(shop)));
        }).RequireRateLimiting(LoginRateLimit);

        auth.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        });

        auth.MapGet("/me", (HttpContext http) =>
        {
            var shop = http.CurrentShop();
            return Results.Ok(new StaffMeDto(
                http.User.FindFirstValue(ClaimTypes.Name) ?? "", http.User.FindFirstValue(ClaimTypes.Email) ?? "", ToDto(shop)));
        }).RequireAuthorization().AddEndpointFilter(Tenancy.FromStaffCookie);

        var staff = app.MapGroup("/api/staff").RequireAuthorization().AddEndpointFilter(Tenancy.FromStaffCookie);

        staff.MapGet("/orders", async (HttpContext http, string? date, StaffOrderService service, SlotService slots, CancellationToken ct) =>
        {
            var shop = http.CurrentShop();
            DateOnly day;
            if (string.IsNullOrEmpty(date)) day = slots.TodayFor(shop);
            else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                return Problems.Validation("date", "Use the format yyyy-MM-dd.");
            return Results.Ok(await service.ListAsync(day, ct));
        });

        staff.MapPost("/orders/{id:guid}/status", (Guid id, ChangeStatusRequest request, StaffOrderService service, CancellationToken ct) =>
            service.ChangeStatusAsync(id, request, ct));

        app.MapHub<BoardHub>("/hubs/board");
    }

    public static ShopDto ToDto(Domain.Shop shop) => new(shop.Slug, shop.Name, shop.TimeZoneId);
}

/// <summary>Writes a response body exactly as it was stored, so a replayed request gets byte-identical JSON.</summary>
public sealed class StoredJsonResult(int statusCode, string body, string location, bool replayed) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        http.Response.StatusCode = statusCode;
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.Headers.Location = location;
        if (replayed) http.Response.Headers["Idempotent-Replayed"] = "true";
        await http.Response.WriteAsync(body);
    }
}
