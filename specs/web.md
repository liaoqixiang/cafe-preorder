# Web

Customers order on a phone, often one-handed, in a queue. Staff use a
tablet on the counter. Both screens have to cope with the failures the API
reports, not just the happy path.

## Behaviour

- Customer flow: menu, cart, pickup slot, details, confirmation, then a status page.
- A full slot is shown unavailable. If the chosen slot fills during checkout, the customer is told and picks another without losing the cart.
- "Place order" generates one `Idempotency-Key` per intent and reuses it on retry.
- The staff board shows today's orders grouped by slot, updates live, and moves an order on with one tap. After `stale_version` it shows a clear message and the fresh order.
- Times are shown in the shop's time zone, prices formatted from integer cents.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-19 | A customer can go from menu to cart to slot to confirmation to the status page on a 360 px wide screen. | `e2e/order-pickup.spec.ts` |
| AC-20 | A full slot is shown as unavailable. If the chosen slot fills while the customer is confirming, they are told so and can pick another slot without losing the cart. | `e2e/slot-filled-during-checkout.spec.ts` |
| AC-21 | A double tap on "Place order", or a retry after a dropped connection, creates one order. | `e2e/no-duplicate-order.spec.ts` |
| AC-22 | The customer flow can be completed with the keyboard alone and has no serious or critical axe violations. | `e2e/a11y.spec.ts` |
| AC-23 | The staff board lists today's orders grouped by slot, updates live, changes status with one tap, and shows a clear message and the fresh order when an update was stale. | `e2e/staff-board.spec.ts` |

## Not in scope

Native apps. Multiple languages.
