namespace CafePreorder.Api.Infrastructure;

/// <summary>
/// Refuses browser requests from another origin to anything that can act on a staff cookie: every hub request
/// (WebSocket handshakes are not covered by CORS) and every API request that is not a plain read.
///
/// SameSite=Strict alone is not enough here. It works by site, not origin, and on a shared hosting domain that is
/// not on the Public Suffix List (azurecontainerapps.io is not) every other app on that domain is the same site.
/// See docs/reviews/2026-12-25-security.md, finding 1.
///
/// Requests without an Origin header (curl, server-to-server, tests) are let through: the attack needs a browser,
/// and browsers always send Origin on these requests.
/// </summary>
public sealed class SameOriginMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (Guarded(http.Request) && http.Request.Headers.Origin is { Count: > 0 } origin && !IsOwnOrigin(http.Request, origin.ToString()))
        {
            await Problems.Create(403, ErrorCodes.CrossOrigin, "Requests from another site are not accepted.")
                .ExecuteAsync(http);
            return;
        }
        await next(http);
    }

    private static bool Guarded(HttpRequest request) =>
        request.Path.StartsWithSegments("/hubs") ||
        (request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method));

    /// <summary>
    /// The origin's host and port must be the host the browser asked for. Behind nginx that is X-Forwarded-Host,
    /// which nginx always overwrites, so a client cannot choose it; reached directly it is the Host header.
    /// </summary>
    private static bool IsOwnOrigin(HttpRequest request, string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false; // includes "null"
        var host = request.Headers["X-Forwarded-Host"].FirstOrDefault() ?? request.Host.Value;
        return string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase);
    }
}
