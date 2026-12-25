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

        // Each failure with the status and code the contract gives it.
        var expected = new List<(HttpResponseMessage Response, int Status, string Code)>
        {
            (await Client.GetAsync("/api/shops/no-such-shop/menu"), 404, ErrorCodes.NotFound),
            (await Client.GetAsync("/api/nothing-here"), 404, ErrorCodes.NotFound),                     // unmatched route
            (await Client.DeleteAsync($"/api/shops/{shop.Slug}/menu"), 405, ErrorCodes.MethodNotAllowed),
            (await Client.GetAsync("/api/staff/orders"), 401, ErrorCodes.Unauthorized),
            (await Client.PostAsJsonAsync("/api/auth/login", new { shopSlug = shop.Slug, email = "x", password = "y" }),
                401, ErrorCodes.InvalidCredentials),
            (await Client.PlaceOrderAsync(shop, new { slotId = slot.Id, lines = Array.Empty<object>() }), 422, ErrorCodes.ValidationFailed),
            (await Client.PostAsync($"/api/shops/{shop.Slug}/orders",
                new StringContent("{not json", System.Text.Encoding.UTF8, "application/json")), 400, ErrorCodes.ValidationFailed), // no key
            (await PostWithKey($"/api/shops/{shop.Slug}/orders", "{not json"), 400, ErrorCodes.ValidationFailed),             // bad JSON
            (await staff.PostAsJsonAsync($"/api/staff/orders/{Guid.NewGuid()}/status", new { status = "Ready", version = 1 }),
                404, ErrorCodes.NotFound),
        };
        var failures = expected.Select(e => e.Response).ToList();

        foreach (var (response, status, code) in expected)
        {
            await response.AssertProblemAsync(status, code);
            var problem = await response.ProblemAsync();
            Assert.Equal(status, problem.GetProperty("status").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
            Assert.Equal(Assert.Single(response.Headers.GetValues(CorrelationIdMiddleware.Header)),
                problem.GetProperty("correlationId").GetString());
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

    // AC-31
    [Fact]
    public async Task StaffSession_SurvivesRestartAndReplicas()
    {
        var shop = await Factory.CreateShopAsync();
        var login = await Factory.CreateClient().PostAsJsonAsync("/api/auth/login",
            new { shopSlug = shop.Slug, email = shop.StaffEmail, password = Support.TestData.StaffPassword });
        login.EnsureSuccessStatusCode();
        var cookie = login.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

        // The key ring that encrypted the cookie is in the database, not in the process or its file system.
        Assert.True(await Factory.WithDbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
            .CountAsync(db.DataProtectionKeys)) > 0);

        // A second API instance on the same database (a restart, a new revision, another replica) accepts it.
        await using var other = new ApiFactory(Fixture.ConnectionString);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Cookie", cookie);
        var me = await other.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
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
