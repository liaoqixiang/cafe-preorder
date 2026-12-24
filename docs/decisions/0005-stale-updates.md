# 0005 Lost updates between staff tablets

**Decision:** an integer `Version` on each order, sent by the client and used as an EF Core concurrency token.

- The client sends the version it last saw. If it differs from the stored one, answer `409 stale_version` with the
  current order, and change nothing.
- The update itself is `... WHERE "Id" = @id AND "Version" = @read`, so two requests that both read version 1 at the
  same moment cannot both win; the loser gets `DbUpdateConcurrencyException` and the same `409`.
- The board then shows the fresh order the server returned.

Why not PostgreSQL's `xmin`: the version is part of the contract the client sees, so it should be a real column
that the API owns.
