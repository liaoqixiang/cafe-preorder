import { useEffect, useRef, useState } from 'react';
import { ApiError, api } from '../api/client.ts';
import type { OrderStatus, OrderStatusView, Shop } from '../api/types.ts';
import { formatShopTime } from '../lib/time.ts';
import { Link } from '../router.tsx';
import { SiteHeader } from './SiteHeader.tsx';

export const POLL_MS = 5000;

const DESCRIPTIONS: Record<OrderStatus, string> = {
  Placed: 'Sent to the cafe. Waiting for them to accept it.',
  Accepted: 'The cafe has accepted your order and is making it.',
  Ready: 'Your order is ready. Collect it from the counter.',
  Collected: 'Collected. Enjoy!',
  Cancelled: 'The cafe has cancelled this order. Please talk to the staff at the counter.',
};

const LABELS: Record<OrderStatus, string> = {
  Placed: 'Placed',
  Accepted: 'Being made',
  Ready: 'Ready to collect',
  Collected: 'Collected',
  Cancelled: 'Cancelled',
};

export function OrderStatusPage({ slug, code }: { slug: string; code: string }) {
  const [shop, setShop] = useState<Shop | null>(null);
  const [order, setOrder] = useState<OrderStatusView | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [checkFailed, setCheckFailed] = useState(false);
  const [announcement, setAnnouncement] = useState('');
  const lastStatus = useRef<OrderStatus | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    headingRef.current?.focus();
  }, []);

  useEffect(() => {
    document.title = order ? `Order ${order.code}: ${LABELS[order.status]}` : `Order ${code}`;
  }, [order, code]);

  // The status lookup has no time zone, so the shop's comes from the menu endpoint.
  useEffect(() => {
    const controller = new AbortController();
    api
      .getMenu(slug, controller.signal)
      .then((m) => setShop(m.shop))
      .catch(() => undefined);
    return () => controller.abort();
  }, [slug]);

  useEffect(() => {
    let timer: number | undefined;
    let stopped = false;
    const controller = new AbortController();

    async function check() {
      try {
        const next = await api.getOrderStatus(slug, code, controller.signal);
        if (stopped) return;
        setOrder(next);
        setCheckFailed(false);
        if (lastStatus.current !== null && lastStatus.current !== next.status) {
          setAnnouncement(`Order ${next.code} update: ${DESCRIPTIONS[next.status]}`);
        }
        lastStatus.current = next.status;
        if (next.status === 'Collected' || next.status === 'Cancelled') return;
      } catch (e) {
        if (stopped) return;
        if (e instanceof ApiError && e.code === 'not_found') {
          setError("We couldn't find that order. Check the code and the link.");
          return;
        }
        setCheckFailed(true);
      }
      timer = window.setTimeout(() => void check(), POLL_MS);
    }

    void check();
    return () => {
      stopped = true;
      controller.abort();
      window.clearTimeout(timer);
    };
  }, [slug, code]);

  return (
    <>
      <SiteHeader />
      <main className="page" id="main">
        <h1 ref={headingRef} tabIndex={-1}>
          {shop ? `Your order at ${shop.name}` : 'Your order'}
        </h1>

        {error ? (
          <div className="notice notice-error" role="alert">
            {error}
          </div>
        ) : order === null ? (
          <p role="status">Checking your order…</p>
        ) : (
          <section className="card" aria-label="Order status">
            <p>Show this code at the counter:</p>
            <p className="order-code" data-testid="order-code">
              {order.code}
            </p>
            <p>
              Status:{' '}
              <span className={`status-badge status-${order.status}`} data-testid="order-status">
                {LABELS[order.status]}
              </span>
            </p>
            <p>{DESCRIPTIONS[order.status]}</p>
            <dl className="plain-list">
              <div className="summary-row">
                <dt>Name</dt>
                <dd>{order.firstName}</dd>
              </div>
              <div className="summary-row">
                <dt>Pick-up time</dt>
                <dd>{shop ? formatShopTime(order.slotStartUtc, shop.timeZone) : '…'}</dd>
              </div>
            </dl>
            {order.status !== 'Collected' && order.status !== 'Cancelled' && (
              <p className="hint">This page checks for updates every few seconds. You can leave it open.</p>
            )}
            {checkFailed && <p className="hint">We can't check for updates right now. We'll keep trying.</p>}
          </section>
        )}

        <div role="status" aria-live="polite" className="visually-hidden" data-testid="status-announcer">
          {announcement}
        </div>

        <p>
          <Link href={`/s/${encodeURIComponent(slug)}`}>Order something else</Link>
        </p>
      </main>
    </>
  );
}
