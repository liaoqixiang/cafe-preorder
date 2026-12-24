using System.Security.Claims;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CafePreorder.Api.Features;

public static class Claims
{
    public const string ShopId = "shop_id";
}

/// <summary>
/// The two ways a request gets its tenant. Public routes name the shop by slug; staff routes take it from the
/// signed-in user's cookie and never from the URL or body, so a staff member cannot ask for another shop.
/// </summary>
public static class Tenancy
{
    public const string CurrentShopItem = "current-shop";

    /// <summary>Endpoint filter for /api/shops/{slug}/...: resolves the shop or answers 404.</summary>
    public static async ValueTask<object?> ResolveBySlug(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var slug = http.Request.RouteValues["slug"]?.ToString() ?? "";
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        // Shop is not shop-scoped, so no filter needs bypassing here.
        var shop = await db.Shops.AsNoTracking().SingleOrDefaultAsync(s => s.Slug == slug, http.RequestAborted);
        if (shop is null) return Problems.NotFound("Shop");

        http.RequestServices.GetRequiredService<TenantContext>().Set(shop.Id);
        http.Items[CurrentShopItem] = shop;
        return await next(ctx);
    }

    /// <summary>Endpoint filter for staff routes: the tenant is the shop in the auth cookie.</summary>
    public static async ValueTask<object?> FromStaffCookie(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        if (!TryGetStaffShop(http.User, out var shopId))
            return Problems.Create(401, ErrorCodes.Unauthorized, "Sign in as staff first.");

        http.RequestServices.GetRequiredService<TenantContext>().Set(shopId);
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        var shop = await db.Shops.AsNoTracking().SingleOrDefaultAsync(s => s.Id == shopId, http.RequestAborted);
        if (shop is null) return Problems.Create(401, ErrorCodes.Unauthorized, "Sign in as staff first.");
        http.Items[CurrentShopItem] = shop;
        return await next(ctx);
    }

    public static bool TryGetStaffShop(ClaimsPrincipal user, out Guid shopId)
    {
        shopId = Guid.Empty;
        return user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(Claims.ShopId), out shopId);
    }

    public static Shop CurrentShop(this HttpContext http) =>
        http.Items[CurrentShopItem] as Shop ?? throw new InvalidOperationException("No shop resolved for this request.");
}
