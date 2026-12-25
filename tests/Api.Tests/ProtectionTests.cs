using System.Net;
using System.Net.Http.Json;
using Api.Tests.Support;
using CafePreorder.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

public sealed class ProtectionTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-29
    [Fact]
    public async Task Security_CrossOriginRequestsRejected()
    {
        var shop = await Factory.CreateShopAsync();
        var staff = await Factory.StaffClientAsync(shop);
        var placed = await Client.PlaceOkAsync(shop);

        HttpRequestMessage StatusChange(string? origin, string? forwardedHost = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/staff/orders/{placed.Id}/status")
            {
                Content = JsonContent.Create(new { status = "Accepted", version = 1 }),
            };
            if (origin is not null) request.Headers.Add("Origin", origin);
            if (forwardedHost is not null) request.Headers.Add("X-Forwarded-Host", forwardedHost);
            return request;
        }

        // A page on another site, even one on the same hosting domain, cannot act with the staff cookie.
        await (await staff.SendAsync(StatusChange("https://attacker.azurecontainerapps.io"))).AssertProblemAsync(403, "cross_origin");
        await (await staff.SendAsync(StatusChange("null"))).AssertProblemAsync(403, "cross_origin");
        Assert.Equal(OrderStatus.Placed,
            await Factory.WithDbAsync(db => db.Orders.Where(o => o.Id == placed.Id).Select(o => o.Status).SingleAsync(), shop.Id));

        // Nor open the live board: the SignalR negotiate and the WebSocket handshake are both under /hubs.
        var negotiate = new HttpRequestMessage(HttpMethod.Post, "/hubs/board/negotiate?negotiateVersion=1");
        negotiate.Headers.Add("Origin", "https://attacker.azurecontainerapps.io");
        await (await staff.SendAsync(negotiate)).AssertProblemAsync(403, "cross_origin");

        // Behind nginx the browser's host arrives as X-Forwarded-Host; the origin must match that host.
        await (await staff.SendAsync(StatusChange("https://attacker.example", forwardedHost: "cafe.example"))).AssertProblemAsync(403, "cross_origin");
        Assert.Equal(HttpStatusCode.OK, (await staff.SendAsync(StatusChange("https://cafe.example", forwardedHost: "cafe.example"))).StatusCode);

        // The app's own origin works; so do callers that send no Origin at all (not browsers) and plain reads.
        var second = await Client.PlaceOkAsync(shop);
        var own = new HttpRequestMessage(HttpMethod.Post, $"/api/staff/orders/{second.Id}/status")
        {
            Content = JsonContent.Create(new { status = "Accepted", version = 1 }),
        };
        own.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.OK, (await staff.SendAsync(own)).StatusCode);
        var read = new HttpRequestMessage(HttpMethod.Get, "/api/staff/orders");
        read.Headers.Add("Origin", "https://attacker.example");
        Assert.Equal(HttpStatusCode.OK, (await staff.SendAsync(read)).StatusCode);
    }

    // AC-30
    [Fact]
    public async Task Login_RateLimited()
    {
        await using var limited = new ApiFactory(Fixture.ConnectionString,
            new Dictionary<string, string?> { ["RateLimiting:LoginsPerMinute"] = "3" });
        var shop = await limited.CreateShopAsync();
        var client = limited.CreateClient();

        Task<HttpResponseMessage> LoginFrom(string address, string password)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { shopSlug = shop.Slug, email = shop.StaffEmail, password }),
            };
            request.Headers.Add("X-Forwarded-For", address);
            return client.SendAsync(request);
        }

        for (var i = 0; i < 3; i++)
            await (await LoginFrom("203.0.113.7", "wrong guess")).AssertProblemAsync(401, "invalid_credentials");

        // The fourth attempt in the minute is refused before the password is even checked, right or wrong.
        var blocked = await LoginFrom("203.0.113.7", TestData.StaffPassword);
        await blocked.AssertProblemAsync(429, "rate_limited");
        Assert.True(blocked.Headers.Contains("Retry-After"));

        // Someone else, at another address, can still sign in.
        Assert.Equal(HttpStatusCode.OK, (await LoginFrom("203.0.113.8", TestData.StaffPassword)).StatusCode);
    }
}
