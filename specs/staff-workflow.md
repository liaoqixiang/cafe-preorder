# Staff workflow

Two or three tablets behind the counter, all looking at the same orders.
Staff move an order along with one tap. Two taps on the same order at the
same moment must not silently overwrite each other, and the board must stay
current without anyone pressing refresh.

## Behaviour

- Only the transitions in the status diagram (`specs/README.md`) are accepted.
- Every status change carries the `version` the tablet last saw. If the order has moved on, the change is refused with `409 stale_version` and the current order, so the board can show it.
- Cancelling an order gives its place back to the slot.
- The board joins a SignalR group for its own shop and receives `orderCreated` and `orderChanged` events, never another shop's.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-13 | Only the transitions in the status diagram are accepted. Any other returns `409 invalid_transition` and changes nothing. | `Order_InvalidTransitionRejected` |
| AC-14 | A status change carrying a stale `version` returns `409 stale_version` with the current order, and changes nothing. | `Order_StaleVersionRejected` |
| AC-15 | Cancelling an order returns its place to the slot. | `Order_CancelReturnsSlotCapacity` |
| AC-16 | The staff board receives created and changed events for its own shop within 2 seconds, and none for other shops. | `Board_ReceivesOnlyOwnShopEvents` |

## Decisions

- [0005: stale updates](../docs/decisions/0005-stale-updates.md)

## Not in scope

Staff roles and permissions within a shop. Editing order lines.
