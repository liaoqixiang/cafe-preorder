using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Api.Tests.Support;
using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using CafePreorder.Api.Features;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class StaffWorkflowTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-13
    [Fact]
    public async Task Order_InvalidTransitionRejected()
    {
        var shop = await Factory.CreateShopAsync();
        var staff = await Factory.StaffClientAsync(shop);
        var all = Enum.GetValues<OrderStatus>();
        var allowed = new HashSet<(OrderStatus, OrderStatus)>
        {
            (OrderStatus.Placed, OrderStatus.Accepted), (OrderStatus.Placed, OrderStatus.Cancelled),
            (OrderStatus.Accepted, OrderStatus.Ready), (OrderStatus.Accepted, OrderStatus.Cancelled),
            (OrderStatus.Ready, OrderStatus.Collected),
        };

        // Every pair in the diagram, from a real order in each starting state.
        foreach (var from in all)
        foreach (var to in all)
        {
            var order = await OrderInStatus(staff, shop, from);
            var response = await staff.ChangeStatusAsync(order.Id, to, order.Version);
            var after = await Factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id), shop.Id);

            if (allowed.Contains((from, to)))
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{from} -> {to} should be allowed");
                Assert.Equal(to, after.Status);
                Assert.Equal(order.Version + 1, after.Version);
            }
            else
            {
                await response.AssertProblemAsync(409, "invalid_transition");
                Assert.Equal(from, after.Status);
                Assert.Equal(order.Version, after.Version);
            }
        }
    }

    // AC-14
    [Fact]
    public async Task Order_StaleVersionRejected()
    {
        var shop = await Factory.CreateShopAsync();
        var tabletA = await Factory.StaffClientAsync(shop);
        var tabletB = await Factory.StaffClientAsync(shop);
        var placed = await Client.PlaceOkAsync(shop);

        // Both tablets saw version 1. A accepts; B then tries to cancel with what it saw.
        Assert.Equal(HttpStatusCode.OK, (await tabletA.ChangeStatusAsync(placed.Id, OrderStatus.Accepted, 1)).StatusCode);
        var stale = await tabletB.ChangeStatusAsync(placed.Id, OrderStatus.Cancelled, 1);

        await stale.AssertProblemAsync(409, "stale_version");
        var current = (await stale.ProblemAsync()).GetProperty("order");
        Assert.Equal("Accepted", current.GetProperty("status").GetString());
        Assert.Equal(2, current.GetProperty("version").GetInt32());
        var stored = await Factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == placed.Id), shop.Id);
        Assert.Equal(OrderStatus.Accepted, stored.Status);

        // Genuinely parallel: ten tablets send the same change with the same version. Exactly one wins.
        var race = await Client.PlaceOkAsync(shop);
        var tablets = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Factory.StaffClientAsync(shop)));
        using var go = new ManualResetEventSlim(false);
        var tasks = tablets.Select(t => Task.Run(async () => { go.Wait(); return await t.ChangeStatusAsync(race.Id, OrderStatus.Accepted, 1); })).ToList();
        await Task.Delay(100);
        go.Set();
        var results = await Task.WhenAll(tasks);

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var r in results.Where(r => r.StatusCode != HttpStatusCode.OK))
            await r.AssertProblemAsync(409, "stale_version");
        var raced = await Factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == race.Id), shop.Id);
        Assert.Equal(2, raced.Version);
    }

    // AC-15
    [Fact]
    public async Task Order_CancelReturnsSlotCapacity()
    {
        var shop = await Factory.CreateShopAsync(slotCapacity: 2);
        var staff = await Factory.StaffClientAsync(shop);
        var slot = (await Client.FirstSlotAsync(shop)).Id;
        var first = await Client.PlaceOkAsync(shop, slot);
        await Client.PlaceOkAsync(shop, slot);

        var full = await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (shop.Item("Scone"), 1)));
        await full.AssertProblemAsync(409, "slot_full");

        Assert.Equal(HttpStatusCode.OK, (await staff.ChangeStatusAsync(first.Id, OrderStatus.Cancelled, 1)).StatusCode);
        Assert.Equal(1, (await Client.GetSlotsAsync(shop)).Single(s => s.Id == slot).Remaining);

        var again = await Client.PlaceOrderAsync(shop, TestData.OrderBody(slot, (shop.Item("Scone"), 1)));
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(0, (await Client.GetSlotsAsync(shop)).Single(s => s.Id == slot).Remaining);
    }

    // AC-16
    [Fact]
    public async Task Board_ReceivesOnlyOwnShopEvents()
    {
        var shopA = await Factory.CreateShopAsync();
        var shopB = await Factory.CreateShopAsync();
        var staffA = await Factory.StaffClientAsync(shopA);
        var staffB = await Factory.StaffClientAsync(shopB);

        await using var boardA = await ConnectBoard(shopA);
        await using var boardB = await ConnectBoard(shopB);

        var placed = await Client.PlaceOkAsync(shopA);
        var created = await boardA.Next(BoardNotifier.OrderCreated);
        Assert.Equal(placed.Id, created.Id);

        Assert.Equal(HttpStatusCode.OK, (await staffA.ChangeStatusAsync(placed.Id, OrderStatus.Accepted, 1)).StatusCode);
        var changed = await boardA.Next(BoardNotifier.OrderChanged);
        Assert.Equal(OrderStatus.Accepted, changed.Status);
        Assert.Equal(2, changed.Version);

        // B's board saw nothing of A's. Then prove B's board does work, so silence is meaningful.
        var orderB = await Client.PlaceOkAsync(shopB);
        Assert.Equal(orderB.Id, (await boardB.Next(BoardNotifier.OrderCreated)).Id);
        Assert.DoesNotContain(boardB.Received, e => e.Order.Id == placed.Id);
        Assert.DoesNotContain(boardA.Received, e => e.Order.Id == orderB.Id);

        // Without a staff cookie the hub refuses the connection.
        var anonymous = new HubConnectionBuilder()
            .WithUrl(new Uri(Factory.Server.BaseAddress, "/hubs/board"), o =>
            {
                o.HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
            }).Build();
        await Assert.ThrowsAnyAsync<Exception>(() => anonymous.StartAsync());
        _ = staffB;
    }

    private async Task<StaffOrderDto> OrderInStatus(HttpClient staff, TestShop shop, OrderStatus status)
    {
        var placed = await Client.PlaceOkAsync(shop);
        var path = status switch
        {
            OrderStatus.Placed => [],
            OrderStatus.Accepted => [OrderStatus.Accepted],
            OrderStatus.Ready => [OrderStatus.Accepted, OrderStatus.Ready],
            OrderStatus.Collected => [OrderStatus.Accepted, OrderStatus.Ready, OrderStatus.Collected],
            OrderStatus.Cancelled => new[] { OrderStatus.Cancelled },
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };
        var version = 1;
        foreach (var step in path)
        {
            var r = await staff.ChangeStatusAsync(placed.Id, step, version);
            r.EnsureSuccessStatusCode();
            version++;
        }
        var list = await staff.GetFromJsonAsync<List<StaffOrderDto>>("/api/staff/orders?date=2027-03-11", TestData.Json);
        return list!.Single(o => o.Id == placed.Id);
    }

    private async Task<Board> ConnectBoard(TestShop shop)
    {
        // Sign in through the API and send the same cookie a browser would.
        var login = await Factory.CreateClient().PostAsJsonAsync("/api/auth/login",
            new { shopSlug = shop.Slug, email = shop.StaffEmail, password = TestData.StaffPassword });
        var cookie = login.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(Factory.Server.BaseAddress, "/hubs/board"), o =>
            {
                o.HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.Headers["Cookie"] = cookie;
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()))
            .Build();
        var board = new Board(connection);
        await connection.StartAsync();
        return board;
    }

    private sealed class Board : IAsyncDisposable
    {
        private readonly HubConnection _connection;
        private readonly BlockingCollection<(string Method, StaffOrderDto Order)> _events = new();
        public ConcurrentBag<(string Method, StaffOrderDto Order)> Received { get; } = new();

        public Board(HubConnection connection)
        {
            _connection = connection;
            foreach (var method in new[] { BoardNotifier.OrderCreated, BoardNotifier.OrderChanged })
                connection.On<StaffOrderDto>(method, order => { Received.Add((method, order)); _events.Add((method, order)); });
        }

        /// <summary>The next event, which must arrive within 2 seconds (AC-16).</summary>
        public Task<StaffOrderDto> Next(string method) => Task.Run(() =>
        {
            Assert.True(_events.TryTake(out var e, TimeSpan.FromSeconds(2)), $"No {method} event within 2 seconds.");
            Assert.Equal(method, e.Method);
            return e.Order;
        });

        public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
    }
}

public sealed class OutboxTests(ApiFixture fixture) : ApiTest(fixture)
{
    // AC-17
    [Fact]
    public async Task Outbox_WrittenInSameTransaction()
    {
        var shop = await Factory.CreateShopAsync();
        var staff = await Factory.StaffClientAsync(shop);
        var placed = await Client.PlaceOkAsync(shop);
        Assert.Equal(HttpStatusCode.OK, (await staff.ChangeStatusAsync(placed.Id, OrderStatus.Accepted, 1)).StatusCode);

        // Rolled back: the change to Ready and its outbox message disappear together.
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(shop.Id);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var service = scope.ServiceProvider.GetRequiredService<StaffOrderService>();
            await using var tx = await db.Database.BeginTransactionAsync();

            var result = await service.ChangeStatusAsync(placed.Id, new ChangeStatusRequest(OrderStatus.Ready, 2), default);
            Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.HttpResults.Ok<StaffOrderDto>>(result);
            Assert.Equal(1, await db.OutboxMessages.CountAsync()); // visible inside the transaction

            await tx.RollbackAsync();
        }
        var (status, messages) = await Factory.WithDbAsync(async db =>
            ((await db.Orders.AsNoTracking().SingleAsync(o => o.Id == placed.Id)).Status, await db.OutboxMessages.CountAsync()), shop.Id);
        Assert.Equal(OrderStatus.Accepted, status);
        Assert.Equal(0, messages);

        // Committed: exactly one message, for this order, created at the same moment as the status change.
        Assert.Equal(HttpStatusCode.OK, (await staff.ChangeStatusAsync(placed.Id, OrderStatus.Ready, 2)).StatusCode);
        var (order, outbox) = await Factory.WithDbAsync(async db =>
            (await db.Orders.AsNoTracking().SingleAsync(o => o.Id == placed.Id), await db.OutboxMessages.AsNoTracking().ToListAsync()), shop.Id);
        var message = Assert.Single(outbox);
        Assert.Equal(StaffOrderService.OrderReadyMessage, message.Type);
        Assert.Contains(placed.Id.ToString(), message.Payload);
        Assert.Equal(order.UpdatedUtc, message.CreatedUtc);
        Assert.Null(message.ProcessedUtc);
    }

    // AC-18
    [Fact]
    public async Task Outbox_RedeliveryDoesNotDuplicateNotification()
    {
        // The dispatcher serves every shop; deliver whatever earlier tests left so the counts below are ours.
        while (await DispatchAsync() > 0) { }

        var shop = await Factory.CreateShopAsync();
        var staff = await Factory.StaffClientAsync(shop);
        var placed = await Client.PlaceOkAsync(shop);
        await staff.ChangeStatusAsync(placed.Id, OrderStatus.Accepted, 1);
        await staff.ChangeStatusAsync(placed.Id, OrderStatus.Ready, 2);

        // Two dispatcher instances at once: SKIP LOCKED means only one claims the message.
        var counts = await Task.WhenAll(DispatchAsync(), DispatchAsync());
        Assert.Equal(1, counts.Sum());

        // Simulate a dispatcher that sent the notification and then died before marking the message processed:
        // the lease expires and the message is delivered again.
        await Factory.WithDbAsync(db => db.OutboxMessages.ExecuteUpdateAsync(u => u
            .SetProperty(m => m.ProcessedUtc, (DateTime?)null)
            .SetProperty(m => m.LockedUntilUtc, (DateTime?)null)), shop.Id);
        Assert.Equal(1, await DispatchAsync());

        var (sent, message) = await Factory.WithDbAsync(async db =>
            (await db.SentNotifications.CountAsync(n => n.OrderId == placed.Id), await db.OutboxMessages.SingleAsync()), shop.Id);
        Assert.Equal(1, sent);
        Assert.NotNull(message.ProcessedUtc);
        Assert.Equal(2, message.Attempts);
        Assert.Single(Factory.Logs.Entries, e => e.Message.Contains($"order {placed.Code} for Mere is ready"));
        Assert.DoesNotContain(Factory.Logs.Entries, e => e.Message.Contains("021 555 0101"));

        // Nothing left to deliver.
        Assert.Equal(0, await DispatchAsync());
    }

    private async Task<int> DispatchAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync();
    }
}
