# Notifications

When an order is ready, the customer is told. The message must not be lost
if the app crashes right after saving, and must not be sent twice if the
sender crashes right after sending.

## Behaviour

- Moving an order to `Ready` writes an outbox message in the same transaction as the status change.
- A background dispatcher claims messages with `FOR UPDATE SKIP LOCKED` and a 30-second lease, so two instances never work on the same message and a message held by a crashed instance is picked up again.
- Delivery is at least once. The receiver records each message id and ignores one it has already handled.
- The channel is a logged stub behind an interface. No real SMS is sent.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-17 | Moving an order to `Ready` writes an outbox message in the same database transaction. If the transaction rolls back there is no message. | `Outbox_WrittenInSameTransaction` |
| AC-18 | The dispatcher delivers each message at least once, and redelivering the same message does not produce a second notification. | `Outbox_RedeliveryDoesNotDuplicateNotification` |

## Decisions

- [0004: outbox dispatch](../docs/decisions/0004-outbox-dispatch.md)

## Not in scope

A real SMS provider. Retry back-off and a dead-letter state.
