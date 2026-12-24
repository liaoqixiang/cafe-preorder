# 0002 Where idempotency keys are stored and for how long

**Decision:** a table `IdempotencyRecords` with primary key `(ShopId, Key)`, written in the same transaction as the
order. It stores a SHA-256 of the parsed request, the status code, the exact response body and the `Location`.

Order of work inside the transaction:

1. Insert the key row first. A second request with the same key blocks on the primary key until the first one
   commits, then gets a unique violation, rolls back and replays the stored response. This is what makes a double
   tap safe, not only a later retry.
2. Claim the slot (decision 0001).
3. Insert the order and save the response into the key row.

Only successful responses are stored. A failure (slot full, validation) rolls the key back, so the customer can retry
with the same key once they have fixed the problem. The same key with a different body is `422
idempotency_key_reused`. The hash is of the parsed request, so whitespace or property order does not count as a
different body.

**Retention:** keys are meant to live 24 hours, long enough for any client retry. `CreatedUtc` is indexed for a
cleanup job; the job is not built yet (noted in the README as a known gap).

**Alternatives considered:** Redis with a TTL. Faster, but then the key and the order are in different stores and
cannot commit together, and it is one more service to run.
