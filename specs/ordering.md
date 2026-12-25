# Ordering

The one write a customer makes. It must survive the two things phones do on
a busy morning: many people tapping at once for the last place in a slot,
and one person's request being retried after a dropped connection.

## Behaviour

- An order has 1 or more lines, each with a quantity from 1 to 20, for available items of the same shop.
- An item appears on one line only. Two lines for the same item are `422 validation_failed`; the client sends one line with the combined quantity.
- The total is computed on the server from current prices. The unit price is stored on each line.
- The slot's place is taken in the same statement that checks it is free, so a slot is never oversold. A full slot answers `409 slot_full`; a slot that started or is inside the lead time answers `409 slot_closed`.
- Every order request carries an `Idempotency-Key`. The key is claimed first in the order's transaction. The same key with the same body returns the original response with `Idempotent-Replayed: true`; with a different body it answers `422 idempotency_key_reused`.
- The order code is 6 characters from an alphabet without look-alikes.
- The public status lookup returns the code, first name, status and pickup time, never the phone number.
- Placing orders is rate limited per client address (10 a minute, setting `RateLimiting:OrdersPerMinute`).

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-06 | An order needs at least one line, quantities from 1 to 20, and items that belong to the shop and are available. Otherwise `422 validation_failed` or `409 item_unavailable`. | `Order_RejectsInvalidLines` |
| AC-07 | The total is computed on the server from current prices. A total sent by the client is ignored. | `Order_TotalIsComputedServerSide` |
| AC-08 | With one place left in a slot, 20 simultaneous orders produce exactly one `201` and nineteen `409 slot_full`. The slot is never oversold. | `Order_ConcurrentRequestsNeverOversellSlot` |
| AC-09 | Repeating a request with the same `Idempotency-Key` and the same body returns the original response and creates one order. | `Order_RepeatWithSameKeyCreatesOneOrder` |
| AC-10 | The same `Idempotency-Key` with a different body is rejected with `422 idempotency_key_reused`. | `Order_SameKeyDifferentBodyRejected` |
| AC-11 | The order code is 6 characters from an alphabet without look-alikes (no 0, O, 1, I, L). The public status lookup returns the code, first name, status and pickup time only, never the phone number. | `Order_LookupDoesNotExposePhoneNumber` |
| AC-12 | The public order endpoint is rate limited per client address and answers `429 rate_limited` with `Retry-After`. | `Order_RateLimited` |

## Decisions

- [0001: slot capacity](../docs/decisions/0001-slot-capacity.md)
- [0002: idempotency keys](../docs/decisions/0002-idempotency-keys.md)

## Not in scope

Payments. Customer accounts. Editing an order after it is placed.
