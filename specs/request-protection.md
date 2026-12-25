# Request protection

Staff act through a cookie, from a browser, on a hosting domain the app
shares with other people's apps. Anything that can make that browser send a
request carries the cookie with it. Sign-in is the one public endpoint that
checks a password, so it is the one worth guessing against.

Added after the first security review ([report](../docs/reviews/2026-12-25-security.md), findings 1 to 3).

## Behaviour

- A browser request from another origin is refused with `403 cross_origin` when it goes to the board hub (`/hubs/*`, including the WebSocket handshake) or to any API endpoint that is not a plain read. The origin must match the host the browser asked for; behind nginx that host arrives as `X-Forwarded-Host`, which nginx always sets.
- Requests without an `Origin` header are not refused: the attack needs a browser, and browsers send it.
- SameSite=Strict stays on the cookie. On its own it is not enough: it works by site, and `azurecontainerapps.io` is not on the Public Suffix List, so every other Container App is the same site.
- The staff cookie is always `Secure`. Local HTTP runs opt out with `Auth:AllowInsecureCookie`; Azure never sets it.
- Sign-in is rate limited per client address (10 a minute, setting `RateLimiting:LoginsPerMinute`) and answers `429 rate_limited` with `Retry-After`.
- A failed sign-in takes as long whether the shop, the email or the password was wrong: an unknown shop or email is still checked against a dummy hash.

## Contract changes

New error code `cross_origin` (403). In `api-contract.md`.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-29 | A request with another origin to the board hub or to a state-changing API endpoint gets `403 cross_origin` and changes nothing. The app's own origin, requests with no origin, and plain reads are unaffected. | `Security_CrossOriginRequestsRejected` |
| AC-30 | Sign-in is rate limited per client address and answers `429 rate_limited` with `Retry-After`; another address is unaffected. | `Login_RateLimited` |

## Not in scope

Server-side session revocation on sign-out (review finding 6, accepted for shared counter tablets).
