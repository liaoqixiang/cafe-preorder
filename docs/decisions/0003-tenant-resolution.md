# 0003 How the tenant is resolved

**Decision**

- **Public requests** name the shop in the path: `/api/shops/{slug}/...`. An endpoint filter looks the shop up by
  slug (`Shop` is the tenant itself and has no filter) and sets `TenantContext.ShopId`, or answers `404`.
- **Staff requests** take the shop from the `shop_id` claim in the auth cookie. The URL and body never choose the
  shop. Sign-in names the shop by slug, then looks the user up through the normal filter.
- Every entity with a `ShopId` implements `IShopScoped` and gets a global query filter
  `e.ShopId == CurrentShopId`. With no tenant set the filter matches nothing. A test enumerates the EF model and
  fails if an entity has `ShopId` but no filter.
- Another shop's order is simply not found: `404`, the same response as an id that never existed.

**Contract change:** the spec originally had `GET /api/orders/{code}` with no shop. Serving it would need a
cross-tenant query, which the rules forbid outside the outbox dispatcher, so it moved to
`GET /api/shops/{slug}/orders/{code}`. Codes are unique per shop.

`IgnoreQueryFilters()` appears only in the outbox dispatcher.
