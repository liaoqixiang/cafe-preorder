# 0004 How the outbox dispatcher avoids sending twice

**Decision:** claim with `FOR UPDATE SKIP LOCKED` and a lease, and make the receiver idempotent.

- Moving an order to `Ready` adds an `OutboxMessages` row in the same `SaveChanges` and transaction as the status
  change. A rollback removes both.
- A dispatcher claims a batch in one statement: `UPDATE ... SET LockedUntilUtc = now + 30s, Attempts = Attempts + 1
  WHERE Id IN (SELECT ... WHERE ProcessedUtc IS NULL AND (LockedUntilUtc IS NULL OR LockedUntilUtc < now) ... FOR
  UPDATE SKIP LOCKED) RETURNING *`. Two instances never claim the same message at the same time.
- If a dispatcher dies after sending but before marking the message processed, the lease runs out and the message
  is delivered again. That is the "at least once" part.
- The notification channel is keyed on the outbox message id: `SentNotifications` has the message id as its primary
  key and the sender inserts with `ON CONFLICT DO NOTHING` before sending. A redelivered message finds the row and
  sends nothing. That is the "never twice" part. A real SMS provider would receive the message id as its
  idempotency key in the same way.

**Known limit:** with the stub, a crash between recording the row and the (logged) send would lose that one
notification. With a real provider, the provider-side idempotency key closes that gap.

**Alternatives considered:** a message broker (Azure Service Bus) with duplicate detection. Worth it at higher
volume; for one notification type the database is enough and keeps the write and the message in one transaction.
