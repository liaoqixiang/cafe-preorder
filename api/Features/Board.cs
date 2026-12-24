using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace CafePreorder.Api.Features;

/// <summary>
/// Live staff board. Each connection joins only its own shop's group, taken from the auth cookie, so events
/// for another shop never reach it (AC-16). The hub has no client-callable methods.
/// </summary>
[Authorize]
public sealed class BoardHub : Hub
{
    public static string GroupFor(Guid shopId) => $"shop:{shopId:N}";

    public override async Task OnConnectedAsync()
    {
        if (!Tenancy.TryGetStaffShop(Context.User!, out var shopId))
        {
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(shopId));
        await base.OnConnectedAsync();
    }
}

public sealed class BoardNotifier(IHubContext<BoardHub> hub, ILogger<BoardNotifier> logger)
{
    public const string OrderCreated = "orderCreated";
    public const string OrderChanged = "orderChanged";

    // Sent after commit. A failed push must not fail the request: the board also reloads on reconnect.
    public Task OrderCreatedAsync(Guid shopId, StaffOrderDto order) => SendAsync(shopId, OrderCreated, order);
    public Task OrderChangedAsync(Guid shopId, StaffOrderDto order) => SendAsync(shopId, OrderChanged, order);

    private async Task SendAsync(Guid shopId, string method, StaffOrderDto order)
    {
        try
        {
            await hub.Clients.Group(BoardHub.GroupFor(shopId)).SendAsync(method, order);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not push {Method} for order {OrderCode} to the board", method, order.Code);
        }
    }
}
