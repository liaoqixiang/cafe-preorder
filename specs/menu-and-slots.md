# Menu and slots

The customer's first two screens: what can I order, and when can I pick it
up. A slot offered by mistake, in the past, too soon to prepare, or an hour
out on a daylight-saving day, turns into an angry customer at the counter.

## Behaviour

- The menu lists only the shop's available items. Prices are integer cents.
- Slots are generated for today, in the shop's time zone, from its opening hours, slot length and capacity. They are created on first request for the day.
- A slot is offered only if it starts at least the lead time from now (10 minutes, setting `Ordering:LeadTimeMinutes`).
- Full slots are still listed with `remaining: 0`, so the client can show them as unavailable.
- Only today is offered. After the last slot of the day the list is empty.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-03 | The public menu returns only available items of that shop, with prices as integer cents. | `Menu_ReturnsOnlyAvailableItems` |
| AC-04 | The slot list excludes slots in the past and slots starting within the 10-minute lead time, and shows remaining capacity for the rest. | `Slots_ExcludePastAndInsideLeadTime` |
| AC-05 | Slot times are computed in the shop's time zone and are correct on the days daylight saving starts and ends in `Pacific/Auckland`. | `Slots_CorrectAcrossDaylightSavingChange` |

## Not in scope

Ordering for another day. Menu editing (menus are seeded).
