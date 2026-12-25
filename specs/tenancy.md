# Tenancy

Several cafes share one deployment and one database. A single query that
forgets its shop filter would show one cafe's customers, names and phone
numbers to another. The rule has to hold by default, not by care.

## Behaviour

- Every shop-scoped entity carries `ShopId` and an EF Core global query filter on it.
- Public requests resolve the shop from the `{slug}` in the URL. Staff requests resolve it from the signed-in cookie, never from the URL or the body.
- `IgnoreQueryFilters()` is used in two places only: resolving a shop by slug, and the outbox dispatcher, which serves every shop.
- A request for another shop's data answers `404 not_found`. It never answers `403`, because that would confirm the record exists.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-01 | A staff user of shop A who requests an order of shop B gets `404 not_found`, never the order and never a `403` that confirms it exists. | `Tenancy_StaffCannotReadOtherShopsOrder` |
| AC-02 | Every shop-scoped entity has an EF Core global query filter on `ShopId`. A test enumerates the model and fails when a new shop-scoped entity has none. | `Tenancy_AllShopScopedEntitiesHaveQueryFilter` |

## Decisions

- [0003: tenant resolution](../docs/decisions/0003-tenant-resolution.md)
