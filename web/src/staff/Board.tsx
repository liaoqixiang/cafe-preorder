import { useCallback, useEffect, useRef, useState } from 'react';
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { ApiError, api } from '../api/client.ts';
import type { OrderStatus, StaffMe, StaffOrder } from '../api/types.ts';
import { groupBySlot, isFinished, nextActions, upsertOrder } from '../lib/board.ts';
import { formatCents } from '../lib/money.ts';
import { formatShopTime, shopToday } from '../lib/time.ts';

type Live = 'connecting' | 'live' | 'reconnecting' | 'offline';

interface CardMessage {
  tone: 'warn' | 'error';
  text: string;
}

const STATUS_TEXT: Record<OrderStatus, string> = {
  Placed: 'New',
  Accepted: 'Accepted',
  Ready: 'Ready',
  Collected: 'Collected',
  Cancelled: 'Cancelled',
};

export function Board({ me, onSignedOut }: { me: StaffMe; onSignedOut: () => void }) {
  const tz = me.shop.timeZone;
  const [orders, setOrders] = useState<StaffOrder[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [live, setLive] = useState<Live>('connecting');
  const [messages, setMessages] = useState<Record<string, CardMessage>>({});
  const [pending, setPending] = useState<Record<string, boolean>>({});
  const signedOut = useRef(onSignedOut);
  signedOut.current = onSignedOut;

  const isToday = useCallback(
    (o: StaffOrder) => shopToday(tz, new Date(o.slotStartUtc)) === shopToday(tz),
    [tz],
  );

  const load = useCallback(async () => {
    try {
      const list = await api.staffOrders();
      setOrders(list);
      setLoadError(null);
    } catch (e) {
      if (e instanceof ApiError && e.problem.status === 401) {
        signedOut.current();
        return;
      }
      setLoadError("We couldn't load the orders. They will refresh when the connection is back.");
    }
  }, []);

  // Live updates. The hub uses the same-origin auth cookie and only ever sends this shop's events.
  useEffect(() => {
    let cancelled = false;
    const connection = new HubConnectionBuilder()
      .withUrl('/hubs/board')
      .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 15000, 30000])
      .configureLogging(LogLevel.Warning)
      .build();

    const receive = (order: StaffOrder) => {
      if (!isToday(order)) return;
      setOrders((current) => (current === null ? current : upsertOrder(current, order)));
    };
    connection.on('orderCreated', receive);
    connection.on('orderChanged', receive);
    connection.onreconnecting(() => setLive('reconnecting'));
    connection.onreconnected(() => {
      setLive('live');
      // Events sent while we were away are gone; the list is the source of truth.
      void load();
    });
    connection.onclose(() => {
      if (!cancelled) setLive('offline');
    });

    connection
      .start()
      .then(() => {
        if (cancelled) return;
        setLive('live');
      })
      .catch(() => {
        if (!cancelled) setLive('offline');
      })
      // Load after subscribing, so an order created between the two is not missed.
      .finally(() => {
        if (!cancelled) void load();
      });

    return () => {
      cancelled = true;
      void connection.stop();
    };
  }, [load, isToday]);

  async function change(order: StaffOrder, status: OrderStatus) {
    if (pending[order.id]) return;
    setPending((p) => ({ ...p, [order.id]: true }));
    setMessages(({ [order.id]: _drop, ...rest }) => rest);
    try {
      const updated = await api.changeStatus(order.id, status, order.version);
      setOrders((current) => upsertOrder(current ?? [], updated));
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      if (e.problem.status === 401) {
        signedOut.current();
        return;
      }
      let message: CardMessage;
      if (e.code === 'stale_version' && e.problem.order) {
        const fresh = e.problem.order;
        // The server's copy is the truth: show it in place of the one we had.
        setOrders((current) => upsertOrder(current ?? [], fresh));
        message = {
          tone: 'warn',
          text: `Someone else changed order ${fresh.code} first. It is now ${STATUS_TEXT[fresh.status]}. Check it and tap again if you still need to.`,
        };
      } else if (e.code === 'invalid_transition') {
        void load();
        message = { tone: 'warn', text: `Order ${order.code} can't be changed that way any more. The board has been refreshed.` };
      } else if (e.code === 'not_found') {
        void load();
        message = { tone: 'error', text: `Order ${order.code} could not be found. The board has been refreshed.` };
      } else if (e.kind === 'network') {
        message = { tone: 'error', text: `Couldn't reach the server, so order ${order.code} was not changed. Try again.` };
      } else {
        message = { tone: 'error', text: `Something went wrong changing order ${order.code}. Try again.` };
      }
      setMessages((m) => ({ ...m, [order.id]: message }));
    } finally {
      setPending(({ [order.id]: _done, ...rest }) => rest);
    }
  }

  async function signOut() {
    try {
      await api.logout();
    } finally {
      signedOut.current();
    }
  }

  const groups = orders ? groupBySlot(orders) : [];
  const active = orders ? orders.filter((o) => !isFinished(o.status)).length : 0;

  return (
    <>
      <header className="site-header">
        <p>
          {me.shop.name}: signed in as {me.displayName}
        </p>
      </header>
      <main className="page page-wide" id="main">
        <div className="board-bar">
          <h1>Today's orders</h1>
          <p role="status" className={`live ${live === 'live' ? 'live-on' : 'live-off'}`} data-testid="live-status">
            {live === 'live' && 'Live'}
            {live === 'connecting' && 'Connecting…'}
            {live === 'reconnecting' && 'Reconnecting… the board may be out of date'}
            {live === 'offline' && 'Not live. Use Refresh to see new orders.'}
          </p>
          <div className="actions">
            <button type="button" className="button" onClick={() => void load()}>
              Refresh
            </button>
            <button type="button" className="button" onClick={() => void signOut()}>
              Sign out
            </button>
          </div>
        </div>

        {loadError && (
          <div className="notice notice-error" role="alert">
            {loadError}
          </div>
        )}
        {orders === null && !loadError && <p role="status">Loading orders…</p>}
        {orders !== null && orders.length === 0 && <p>No orders yet today. New orders appear here by themselves.</p>}
        {orders !== null && orders.length > 0 && (
          <p>
            {active} to do, {orders.length} today in all.
          </p>
        )}

        {groups.map((group) => {
          const headingId = `slot-${group.slotId}`;
          return (
            <section key={group.slotId} className="slot-group" aria-labelledby={headingId}>
              <h2 id={headingId}>
                {formatShopTime(group.slotStartUtc, tz)}{' '}
                <span className="hint">
                  ({group.orders.length} {group.orders.length === 1 ? 'order' : 'orders'})
                </span>
              </h2>
              <div className="order-grid">
                {group.orders.map((order) => (
                  <OrderCard
                    key={order.id}
                    order={order}
                    message={messages[order.id]}
                    busy={pending[order.id] === true}
                    onChange={(status) => void change(order, status)}
                  />
                ))}
              </div>
            </section>
          );
        })}
      </main>
    </>
  );
}

function OrderCard({
  order,
  message,
  busy,
  onChange,
}: {
  order: StaffOrder;
  message: CardMessage | undefined;
  busy: boolean;
  onChange: (status: OrderStatus) => void;
}) {
  const headingId = `order-${order.id}`;
  const actions = nextActions(order.status);
  return (
    <article className={`order-card ${isFinished(order.status) ? 'finished' : ''}`} aria-labelledby={headingId} data-order-id={order.id}>
      <h3 id={headingId}>
        <span>
          {order.code} · {order.customerFirstName}
        </span>
        <span className={`status-badge status-${order.status}`} data-testid="staff-order-status">
          {STATUS_TEXT[order.status]}
        </span>
      </h3>
      {message && (
        <div className={`notice ${message.tone === 'error' ? 'notice-error' : ''}`} role="alert">
          {message.text}
        </div>
      )}
      <ul className="plain-list">
        {order.lines.map((l) => (
          <li key={l.menuItemId}>
            {l.quantity} × {l.name}
          </li>
        ))}
      </ul>
      <p>
        {formatCents(order.totalCents)} · <a href={`tel:${order.customerPhone.replace(/\s+/g, '')}`}>{order.customerPhone}</a>
      </p>
      {actions.length > 0 && (
        <div className="actions">
          {actions.map((a) => (
            <button
              key={a.status}
              type="button"
              className={`button ${a.tone === 'danger' ? 'button-danger' : 'button-primary'}`}
              disabled={busy}
              onClick={() => onChange(a.status)}
            >
              {a.label}
              <span className="visually-hidden"> order {order.code}</span>
            </button>
          ))}
        </div>
      )}
    </article>
  );
}
