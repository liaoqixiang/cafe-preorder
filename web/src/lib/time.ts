const formatters = new Map<string, Intl.DateTimeFormat>();

function formatter(timeZone: string, withDay: boolean): Intl.DateTimeFormat {
  const key = `${timeZone}|${withDay}`;
  let f = formatters.get(key);
  if (!f) {
    f = new Intl.DateTimeFormat('en-NZ', {
      timeZone,
      hour: 'numeric',
      minute: '2-digit',
      ...(withDay ? { weekday: 'short', day: 'numeric', month: 'short' } : {}),
    });
    formatters.set(key, f);
  }
  return f;
}

/** A UTC instant shown as a clock time in the shop's time zone (never the browser's), e.g. "11:30 am". */
export function formatShopTime(utcIso: string, timeZone: string): string {
  return formatter(timeZone, false).format(new Date(utcIso));
}

/** As formatShopTime with the day, e.g. "Fri, 25 Dec, 11:30 am". */
export function formatShopDateTime(utcIso: string, timeZone: string): string {
  return formatter(timeZone, true).format(new Date(utcIso));
}

/** Today's date (yyyy-MM-dd) in the shop's time zone. */
export function shopToday(timeZone: string, now: Date = new Date()): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' })
    .formatToParts(now);
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? '';
  return `${get('year')}-${get('month')}-${get('day')}`;
}
