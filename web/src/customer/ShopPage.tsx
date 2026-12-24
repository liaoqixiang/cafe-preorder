import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { ApiError, api } from '../api/client.ts';
import type { Menu, PlaceOrderRequest, Slots } from '../api/types.ts';
import { cartCount, cartLines, pruneCart, setQuantity, toOrderLines, MAX_QUANTITY, type Cart } from '../lib/cart.ts';
import { OrderIntent } from '../lib/idempotency.ts';
import { formatCents, lineTotalCents } from '../lib/money.ts';
import { placeOrderOutcome } from '../lib/place-order-errors.ts';
import { formatShopTime } from '../lib/time.ts';
import { Link, navigate } from '../router.tsx';
import { SiteHeader } from './SiteHeader.tsx';

type Step = 'menu' | 'cart' | 'slot' | 'details' | 'confirm';

const STEPS: ReadonlyArray<{ id: Step; label: string }> = [
  { id: 'menu', label: 'Menu' },
  { id: 'cart', label: 'Your order' },
  { id: 'slot', label: 'Pick-up time' },
  { id: 'details', label: 'Your details' },
  { id: 'confirm', label: 'Confirm' },
];

interface Notice {
  tone: 'warn' | 'error';
  text: string;
}

const PHONE_PATTERN = /^\+?[0-9 ]{7,19}$/;

export function ShopPage({ slug }: { slug: string }) {
  const [menu, setMenu] = useState<Menu | null>(null);
  const [menuError, setMenuError] = useState<string | null>(null);
  const [cart, setCart] = useState<Cart>({});
  const [step, setStep] = useState<Step>('menu');
  const [slots, setSlots] = useState<Slots | null>(null);
  const [slotsLoading, setSlotsLoading] = useState(false);
  const [slotsError, setSlotsError] = useState<string | null>(null);
  const [slotId, setSlotId] = useState<string | null>(null);
  const [firstName, setFirstName] = useState('');
  const [phone, setPhone] = useState('');
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [notice, setNotice] = useState<Notice | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [canRetry, setCanRetry] = useState(false);

  const intent = useRef(new OrderIntent());
  const submittingRef = useRef(false);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const noticeRef = useRef<HTMLDivElement>(null);
  const firstRender = useRef(true);

  const loadMenu = useCallback(async () => {
    setMenuError(null);
    try {
      const m = await api.getMenu(slug);
      setMenu(m);
      setCart((c) => pruneCart(c, m.items));
      return m;
    } catch (e) {
      setMenuError(
        e instanceof ApiError && e.code === 'not_found'
          ? "We couldn't find that cafe. Check the link and try again."
          : "We couldn't load the menu. Check your connection and try again.",
      );
      return null;
    }
  }, [slug]);

  const loadSlots = useCallback(async () => {
    setSlotsLoading(true);
    setSlotsError(null);
    try {
      const s = await api.getSlots(slug);
      setSlots(s);
      // Keep the choice only if it is still offered and has room.
      setSlotId((current) => (s.slots.some((x) => x.id === current && x.remaining > 0) ? current : null));
    } catch {
      setSlotsError("We couldn't load pick-up times. Check your connection and try again.");
    } finally {
      setSlotsLoading(false);
    }
  }, [slug]);

  useEffect(() => {
    void loadMenu();
  }, [loadMenu]);

  useEffect(() => {
    document.title = menu ? `Order from ${menu.shop.name}` : 'Order ahead';
  }, [menu]);

  useEffect(() => {
    if (step === 'slot') void loadSlots();
  }, [step, loadSlots]);

  // Move focus to the new step (or its notice) so keyboard and screen reader users know where they are.
  useEffect(() => {
    if (firstRender.current) {
      firstRender.current = false;
      return;
    }
    (noticeRef.current ?? headingRef.current)?.focus();
  }, [step, notice]);

  function goTo(next: Step) {
    setNotice(null);
    setCanRetry(false);
    setStep(next);
  }

  if (menuError) {
    return (
      <>
        <SiteHeader />
        <main className="page" id="main">
          <h1>Order ahead</h1>
          <div className="notice notice-error" role="alert">
            {menuError}
          </div>
          <button type="button" className="button" onClick={() => void loadMenu()}>
            Try again
          </button>
        </main>
      </>
    );
  }

  if (!menu) {
    return (
      <>
        <SiteHeader />
        <main className="page" id="main">
          <h1>Order ahead</h1>
          <p role="status">Loading the menu…</p>
        </main>
      </>
    );
  }

  const shop = menu.shop;
  const lines = cartLines(cart, menu.items);
  const count = cartCount(cart);
  const totalCents = lineTotalCents(lines);
  const chosenSlot = slots?.slots.find((s) => s.id === slotId) ?? null;

  async function placeOrder() {
    if (submittingRef.current || !slotId) return;
    submittingRef.current = true;
    setSubmitting(true);
    setNotice(null);
    setCanRetry(false);

    const body: PlaceOrderRequest = {
      slotId,
      customerFirstName: firstName.trim(),
      customerPhone: phone.trim(),
      lines: toOrderLines(cart, menu?.items ?? []),
    };
    // Same body as the last attempt (a retry or a double tap) -> same key. A changed body -> a new key.
    const key = intent.current.keyFor(body);

    try {
      const placed = await api.placeOrder(slug, body, key);
      intent.current.reset();
      navigate(`/s/${encodeURIComponent(slug)}/orders/${encodeURIComponent(placed.code)}`);
      return;
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      const outcome = placeOrderOutcome(e);
      switch (outcome.action) {
        case 'choose-slot':
          setSlotId(null);
          setStep('slot');
          setNotice({ tone: 'warn', text: outcome.message });
          void loadSlots();
          break;
        case 'review-cart': {
          const fresh = await loadMenu();
          setCart((c) => pruneCart(c, fresh?.items ?? menu?.items ?? [], outcome.unavailableItemIds));
          setStep('cart');
          setNotice({ tone: 'warn', text: outcome.message });
          break;
        }
        case 'fix-details':
          setFieldErrors(outcome.fieldErrors);
          setStep('details');
          setNotice({ tone: 'error', text: outcome.message });
          break;
        case 'retry-same':
          setCanRetry(true);
          setNotice({ tone: 'error', text: outcome.message });
          break;
      }
    } finally {
      submittingRef.current = false;
      setSubmitting(false);
    }
  }

  function submitDetails(e: FormEvent) {
    e.preventDefault();
    const errors: Record<string, string> = {};
    const name = firstName.trim();
    if (name.length < 1 || name.length > 40) errors.customerFirstName = 'Enter your first name (up to 40 characters).';
    if (!PHONE_PATTERN.test(phone.trim())) errors.customerPhone = 'Enter a phone number of 7 to 15 digits, for example 021 123 4567.';
    setFieldErrors(errors);
    if (Object.keys(errors).length === 0) goTo('confirm');
    else document.getElementById(errors.customerFirstName ? 'first-name' : 'phone')?.focus();
  }

  const stepIndex = STEPS.findIndex((s) => s.id === step);
  const stepLabel = STEPS[stepIndex]?.label ?? '';

  return (
    <>
      <SiteHeader />
      <main className="page" id="main">
        <h1>{shop.name}</h1>
        <nav aria-label="Checkout progress">
          <ol className="steps">
            {STEPS.map((s, i) => (
              <li key={s.id} aria-current={s.id === step ? 'step' : undefined}>
                <span className="visually-hidden">Step {i + 1} of {STEPS.length}: </span>
                {s.label}
              </li>
            ))}
          </ol>
        </nav>

        <h2 ref={headingRef} tabIndex={-1}>
          {stepLabel}
        </h2>

        {notice && (
          <div
            ref={noticeRef}
            tabIndex={-1}
            role="alert"
            className={`notice ${notice.tone === 'error' ? 'notice-error' : ''}`}
          >
            {notice.text}
          </div>
        )}

        {step === 'menu' && (
          <section aria-labelledby="menu-heading" className="card">
            <h3 id="menu-heading" className="visually-hidden">
              Items
            </h3>
            {menu.items.length === 0 ? (
              <p>Nothing is available to order right now.</p>
            ) : (
              <ul className="menu-list">
                {menu.items.map((item) => {
                  const q = cart[item.id] ?? 0;
                  return (
                    <li key={item.id} className="menu-item">
                      <div>
                        <div className="menu-item-name" id={`item-${item.id}`}>
                          {item.name}
                        </div>
                        <div>{formatCents(item.priceCents)}</div>
                      </div>
                      <div className="stepper" role="group" aria-labelledby={`item-${item.id}`}>
                        <button
                          type="button"
                          className="button"
                          aria-label={`One less ${item.name}`}
                          disabled={q === 0}
                          onClick={() => setCart((c) => setQuantity(c, item.id, q - 1))}
                        >
                          −
                        </button>
                        <output aria-label={`${item.name} quantity`} aria-live="polite">
                          {q}
                        </output>
                        <button
                          type="button"
                          className="button"
                          aria-label={`One more ${item.name}`}
                          disabled={q >= MAX_QUANTITY}
                          onClick={() => setCart((c) => setQuantity(c, item.id, q + 1))}
                        >
                          +
                        </button>
                      </div>
                    </li>
                  );
                })}
              </ul>
            )}
            <div className="actions">
              <button type="button" className="button button-primary" disabled={count === 0} onClick={() => goTo('cart')}>
                {count === 0 ? 'Add something to continue' : `Review order (${count} ${count === 1 ? 'item' : 'items'}, ${formatCents(totalCents)})`}
              </button>
            </div>
          </section>
        )}

        {step === 'cart' && (
          <section className="card" aria-label="Your order">
            {lines.length === 0 ? (
              <p>Your order is empty.</p>
            ) : (
              <OrderSummary lines={lines} totalCents={totalCents} />
            )}
            <div className="actions">
              <button type="button" className="button" onClick={() => goTo('menu')}>
                Change items
              </button>
              <button type="button" className="button button-primary" disabled={lines.length === 0} onClick={() => goTo('slot')}>
                Choose pick-up time
              </button>
            </div>
          </section>
        )}

        {step === 'slot' && (
          <section className="card" aria-label="Pick-up time">
            {slotsError && (
              <div className="notice notice-error" role="alert">
                {slotsError}
              </div>
            )}
            {slots === null && slotsLoading && <p role="status">Loading pick-up times…</p>}
            {slots !== null && slots.slots.length === 0 && (
              <p>There are no more pick-up times today. Please come back tomorrow.</p>
            )}
            {slots !== null && slots.slots.length > 0 && (
              <fieldset>
                <legend>When will you pick up? Times are {shop.name} local time.</legend>
                <div className="slot-grid">
                  {slots.slots.map((s) => {
                    const full = s.remaining <= 0;
                    const id = `slot-${s.id}`;
                    return (
                      <div className="slot" key={s.id}>
                        <input
                          type="radio"
                          name="slot"
                          id={id}
                          value={s.id}
                          disabled={full}
                          checked={slotId === s.id}
                          onChange={() => setSlotId(s.id)}
                        />
                        <label htmlFor={id}>
                          <span>{formatShopTime(s.startUtc, shop.timeZone)}</span>
                          <span className="slot-note">{full ? 'Full' : 'Available'}</span>
                        </label>
                      </div>
                    );
                  })}
                </div>
              </fieldset>
            )}
            <div className="actions">
              <button type="button" className="button" onClick={() => goTo('cart')}>
                Back
              </button>
              <button type="button" className="button" disabled={slotsLoading} onClick={() => void loadSlots()}>
                Refresh times
              </button>
              <button type="button" className="button button-primary" disabled={!chosenSlot} onClick={() => goTo('details')}>
                Continue
              </button>
            </div>
          </section>
        )}

        {step === 'details' && (
          <form className="card" onSubmit={submitDetails} noValidate aria-label="Your details">
            <p className="hint">We use these only to call your name and to contact you about this order.</p>
            <div className="field">
              <label htmlFor="first-name">First name</label>
              <input
                id="first-name"
                name="firstName"
                autoComplete="given-name"
                value={firstName}
                maxLength={40}
                required
                aria-invalid={fieldErrors.customerFirstName ? true : undefined}
                aria-describedby={fieldErrors.customerFirstName ? 'first-name-error' : undefined}
                onChange={(e) => setFirstName(e.target.value)}
              />
              {fieldErrors.customerFirstName && (
                <p className="field-error" id="first-name-error">
                  {fieldErrors.customerFirstName}
                </p>
              )}
            </div>
            <div className="field">
              <label htmlFor="phone">Mobile number</label>
              <input
                id="phone"
                name="phone"
                type="tel"
                inputMode="tel"
                autoComplete="tel"
                value={phone}
                required
                aria-invalid={fieldErrors.customerPhone ? true : undefined}
                aria-describedby={fieldErrors.customerPhone ? 'phone-hint phone-error' : 'phone-hint'}
                onChange={(e) => setPhone(e.target.value)}
              />
              <p className="hint" id="phone-hint">
                For example 021 123 4567. We won't share it.
              </p>
              {fieldErrors.customerPhone && (
                <p className="field-error" id="phone-error">
                  {fieldErrors.customerPhone}
                </p>
              )}
            </div>
            <div className="actions">
              <button type="button" className="button" onClick={() => goTo('slot')}>
                Back
              </button>
              <button type="submit" className="button button-primary">
                Continue
              </button>
            </div>
          </form>
        )}

        {step === 'confirm' && (
          <section className="card" aria-label="Confirm your order">
            <OrderSummary lines={lines} totalCents={totalCents} />
            <dl className="plain-list">
              <div className="summary-row">
                <dt>Pick-up time</dt>
                <dd>{chosenSlot ? formatShopTime(chosenSlot.startUtc, shop.timeZone) : 'Not chosen'}</dd>
              </div>
              <div className="summary-row">
                <dt>Name</dt>
                <dd>{firstName.trim()}</dd>
              </div>
              <div className="summary-row">
                <dt>Mobile</dt>
                <dd>{phone.trim()}</dd>
              </div>
            </dl>
            <div className="actions">
              <button type="button" className="button" disabled={submitting} onClick={() => goTo('details')}>
                Back
              </button>
              <button
                type="button"
                className="button button-primary"
                disabled={submitting || !chosenSlot}
                aria-describedby={canRetry ? undefined : 'place-hint'}
                onClick={() => void placeOrder()}
              >
                {submitting ? 'Placing order…' : canRetry ? 'Try again' : 'Place order'}
              </button>
            </div>
            <p className="visually-hidden" id="place-hint">
              Sends your order to {shop.name}.
            </p>
            {submitting && (
              <p role="status" className="hint">
                Sending your order…
              </p>
            )}
          </section>
        )}

        <p>
          <Link href="/">Back to the home page</Link>
        </p>
      </main>
    </>
  );
}

function OrderSummary({
  lines,
  totalCents,
}: {
  lines: ReadonlyArray<{ id: string; name: string; quantity: number; priceCents: number }>;
  totalCents: number;
}) {
  return (
    <div>
      <ul className="plain-list">
        {lines.map((l) => (
          <li key={l.id} className="summary-row">
            <span>
              {l.quantity} × {l.name}
            </span>
            <span>{formatCents(l.quantity * l.priceCents)}</span>
          </li>
        ))}
      </ul>
      <div className="summary-row summary-total">
        <span>Total</span>
        <span>{formatCents(totalCents)}</span>
      </div>
    </div>
  );
}
