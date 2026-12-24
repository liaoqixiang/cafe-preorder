using CafePreorder.Api.Data;
using CafePreorder.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace CafePreorder.Api.Features;

public sealed record SlotDto(Guid Id, DateTime StartUtc, int Capacity, int Remaining);

public sealed class SlotService(AppDbContext db, TimeProvider clock, IConfiguration config)
{
    /// <summary>How far ahead of a slot's start an order must arrive. Spec: 10 minutes.</summary>
    public TimeSpan LeadTime => TimeSpan.FromMinutes(config.GetValue("Ordering:LeadTimeMinutes", 10));

    public static TimeZoneInfo Zone(Shop shop) => TimeZoneInfo.FindSystemTimeZoneById(shop.TimeZoneId);

    public DateOnly TodayFor(Shop shop)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, Zone(shop));
        return DateOnly.FromDateTime(local);
    }

    /// <summary>
    /// Slot start times for one shop-local day, in UTC. Each start is a local wall-clock time converted with the
    /// shop's zone, so the UTC offset changes on daylight saving days. A local time that does not exist (the hour
    /// skipped when clocks go forward) is left out. An ambiguous local time (the repeated hour when clocks go back)
    /// is taken as standard time, which is what TimeZoneInfo does.
    /// </summary>
    public static IReadOnlyList<DateTime> StartTimesUtc(Shop shop, DateOnly localDate)
    {
        var zone = Zone(shop);
        var starts = new List<DateTime>();
        var step = TimeSpan.FromMinutes(shop.SlotMinutes);
        for (var t = shop.OpensAt.ToTimeSpan(); t + step <= shop.ClosesAt.ToTimeSpan(); t += step)
        {
            var local = localDate.ToDateTime(TimeOnly.FromTimeSpan(t), DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(local)) continue;
            starts.Add(TimeZoneInfo.ConvertTimeToUtc(local, zone));
        }
        return starts;
    }

    /// <summary>Creates the day's slots if they do not exist yet. Safe to run concurrently.</summary>
    public async Task EnsureSlotsAsync(Shop shop, DateOnly localDate, CancellationToken ct = default)
    {
        var starts = StartTimesUtc(shop, localDate).ToArray();
        if (starts.Length == 0) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PickupSlots" ("Id", "ShopId", "StartUtc", "LocalDate", "Capacity", "Booked")
            SELECT gen_random_uuid(), {shop.Id}, s, {localDate}, {shop.SlotCapacity}, 0
            FROM unnest({starts}) AS s
            ON CONFLICT ("ShopId", "StartUtc") DO NOTHING
            """, ct);
    }

    /// <summary>Today's slots that can still be ordered for: not started and not inside the lead time.</summary>
    public async Task<List<SlotDto>> UpcomingTodayAsync(Shop shop, CancellationToken ct = default)
    {
        var today = TodayFor(shop);
        await EnsureSlotsAsync(shop, today, ct);
        var earliest = clock.GetUtcNow().UtcDateTime + LeadTime;
        return await db.PickupSlots
            .Where(s => s.LocalDate == today && s.StartUtc >= earliest)
            .OrderBy(s => s.StartUtc)
            .Select(s => new SlotDto(s.Id, s.StartUtc, s.Capacity, s.Capacity - s.Booked))
            .ToListAsync(ct);
    }

    public bool IsOpenForOrders(PickupSlot slot) => slot.StartUtc >= clock.GetUtcNow().UtcDateTime + LeadTime;
}
