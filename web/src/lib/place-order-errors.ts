import type { ApiError } from '../api/client.ts';

/** What the checkout should do after a failed "Place order". Decided by error code, never by message text. */
export type PlaceOrderOutcome =
  | { action: 'choose-slot'; message: string }
  | { action: 'review-cart'; message: string; unavailableItemIds: string[] }
  | { action: 'fix-details'; message: string; fieldErrors: Record<string, string> }
  | { action: 'retry-same'; message: string };

export function placeOrderOutcome(error: ApiError): PlaceOrderOutcome {
  if (error.kind === 'network') {
    return {
      action: 'retry-same',
      message:
        "We couldn't reach the cafe, so we're not sure your order went through. Tap Try again. It's safe: you won't get a second order.",
    };
  }
  const p = error.problem;
  switch (p.code) {
    case 'slot_full':
      return {
        action: 'choose-slot',
        message: 'Sorry, that pick-up time just filled up. Please choose another time. Your order is still here.',
      };
    case 'slot_closed':
      return {
        action: 'choose-slot',
        message: 'That pick-up time is now too soon or has passed. Please choose a later time. Your order is still here.',
      };
    case 'item_unavailable':
      return {
        action: 'review-cart',
        message: 'Sorry, something in your order has just sold out. We have taken it out. Please check your order.',
        unavailableItemIds: p.items ?? [],
      };
    case 'validation_failed': {
      const fieldErrors: Record<string, string> = {};
      for (const [field, messages] of Object.entries(p.errors ?? {})) {
        const first = messages[0];
        if (first !== undefined) fieldErrors[field] = first;
      }
      if (fieldErrors.slotId !== undefined) {
        return { action: 'choose-slot', message: 'Please choose a pick-up time again.' };
      }
      return { action: 'fix-details', message: 'Please check your details.', fieldErrors };
    }
    case 'rate_limited': {
      const wait = error.retryAfterSeconds;
      return {
        action: 'retry-same',
        message:
          wait !== undefined
            ? `Too many orders from this connection. Please wait ${wait} seconds and try again.`
            : 'Too many orders from this connection. Please wait a moment and try again.',
      };
    }
    case 'idempotency_key_reused':
      // The first attempt with this key is still being processed. Retrying the same body with the same key
      // replays its result once it finishes. (A different body never reuses a key: see OrderIntent.)
      return { action: 'retry-same', message: 'Your order is still being sent. Please wait a moment and tap Try again.' };
    default:
      return { action: 'retry-same', message: 'Something went wrong on our side. Please try again.' };
  }
}
