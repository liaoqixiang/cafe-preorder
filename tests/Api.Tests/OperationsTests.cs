using System.Net;
using System.Net.Http.Json;
using Api.Tests.Support;
using CafePreorder.Api.Infrastructure;

namespace Api.Tests;

public sealed class OperationsTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-24
    [Fact]
    public async Task Health_ReadyFailsWhenDatabaseDown()
    {
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync("/readyz")).StatusCode);

        // Same app, pointed at a port where nothing listens.
        await using var broken = new ApiFactory("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=1");
        var client = broken.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/readyz")).StatusCode);
    }

    // AC-25
    [Fact]
    public async Task Errors_UseProblemDetailsWithCode()
    {
        var shop = await Factory.CreateShopAsync();
        var staff = await Factory.StaffClientAsync(shop);
        var slot = await Client.FirstSlotAsync(shop);

        var failures = new List<HttpResponseMessage>
        {
            await Client.GetAsync("/api/shops/no-such-shop/menu"),                                       // 404
            await Client.GetAsync("/api/nothing-here"),                                                  // 404, unmatched route
            await Client.DeleteAsync($"/api/shops/{shop.Slug}/menu"),                                    // 405
            await Client.GetAsync("/api/staff/orders"),                                                  // 401
            await Client.PostAsJsonAsync("/api/auth/login", new { shopSlug = shop.Slug, email = "x", password = "y" }), // 401
            await Client.PlaceOrderAsync(shop, new { slotId = slot.Id, lines = Array.Empty<object>() }), // 422
            await Client.PostAsync($"/api/shops/{shop.Slug}/orders",
                new StringContent("{not json", System.Text.Encoding.UTF8, "application/json")),          // 400, no key
            await PostWithKey($"/api/shops/{shop.Slug}/orders", "{not json"),                            // 400, bad JSON
            await staff.PostAsJsonAsync($"/api/staff/orders/{Guid.NewGuid()}/status", new { status = "Ready", version = 1 }), // 404
        };

        foreach (var response in failures)
        {
            Assert.False(response.IsSuccessStatusCode);
            var problem = await response.ProblemAsync();
            var code = problem.GetProperty("code").GetString();
            Assert.Contains(code!, ErrorCodes.All);
            Assert.Equal((int)response.StatusCode, problem.GetProperty("status").GetInt32());
            Assert.False(problem.TryGetProperty("exception", out _));
        }

        // Every response, success or not, carries a correlation id, and it is the one in the logs for that request.
        var ok = await Client.GetAsync($"/api/shops/{shop.Slug}/menu");
        foreach (var response in failures.Append(ok))
        {
            var id = Assert.Single(response.Headers.GetValues(CorrelationIdMiddleware.Header));
            Assert.Contains(Factory.Logs.Entries, e => e.Scope.TryGetValue("CorrelationId", out var v) && (string?)v == id);
        }

        // An id sent by the caller is kept, and appears in the problem body too.
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/shops/no-such-shop/menu");
        request.Headers.Add(CorrelationIdMiddleware.Header, "caller-chosen-id-123");
        var echoed = await Client.SendAsync(request);
        Assert.Equal("caller-chosen-id-123", Assert.Single(echoed.Headers.GetValues(CorrelationIdMiddleware.Header)));
        Assert.Equal("caller-chosen-id-123", (await echoed.ProblemAsync()).GetProperty("correlationId").GetString());
    }

    private Task<HttpResponseMessage> PostWithKey(string url, string rawJson)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(rawJson, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return Client.SendAsync(request);
    }
}
