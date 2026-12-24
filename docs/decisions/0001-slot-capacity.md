# 0001 How slot capacity is enforced

**Decision:** a single conditional update inside the order transaction, backed by a check constraint.

```sql
UPDATE "PickupSlots" SET "Booked" = "Booked" + 1
WHERE "Id" = @slot AND "ShopId" = @shop AND "Booked" < "Capacity"
```

Zero rows affected means the slot is full: roll back and answer `409 slot_full`. PostgreSQL takes a row lock for
the update, so concurrent orders for the same slot queue on that row and each one re-checks `Booked < Capacity`
after the one before it commits. A `CHECK ("Booked" >= 0 AND "Booked" <= "Capacity")` constraint stops an oversell
even if application code is wrong. Cancelling decrements in the same transaction as the status change.

**Alternatives considered**

- `SELECT ... FOR UPDATE` then check in C#: also correct, but two round trips and the lock is held across them.
- Counting orders per slot (`COUNT(*) < capacity`) under `SERIALIZABLE`: correct, but needs retry handling for
  serialization failures and gets slower as orders grow.
- Optimistic concurrency on the slot row: correct, but under a rush most requests would fail and retry.

**Proof:** `Order_ConcurrentRequestsNeverOversellSlot` fires 20 parallel requests at the last place. Removing the
`Booked < Capacity` condition makes it fail.
