import type { OrderStatus, StaffOrder } from '../api/types.ts';

export interface NextAction {
  status: OrderStatus;
  label: string;
  tone: 'primary' | 'danger';
}

/** The status diagram from the spec: Placed -> Accepted -> Ready -> Collected; Placed and Accepted may be Cancelled. */
export function nextActions(status: OrderStatus): NextAction[] {
  switch (status) {
    case 'Placed':
      return [
        { status: 'Accepted', label: 'Accept', tone: 'primary' },
        { status: 'Cancelled', label: 'Cancel', tone: 'danger' },
      ];
    case 'Accepted':
      return [
        { status: 'Ready', label: 'Ready', tone: 'primary' },
        { status: 'Cancelled', label: 'Cancel', tone: 'danger' },
      ];
    case 'Ready':
      return [{ status: 'Collected', label: 'Collected', tone: 'primary' }];
    case 'Collected':
    case 'Cancelled':
      return [];
  }
}

export interface SlotGroup {
  slotId: string;
  slotStartUtc: string;
  orders: StaffOrder[];
}

/** Groups orders by pickup slot, slots in time order, orders within a slot oldest first. */
export function groupBySlot(orders: readonly StaffOrder[]): SlotGroup[] {
  const groups = new Map<string, SlotGroup>();
  for (const order of orders) {
    let group = groups.get(order.slotId);
    if (!group) {
      group = { slotId: order.slotId, slotStartUtc: order.slotStartUtc, orders: [] };
      groups.set(order.slotId, group);
    }
    group.orders.push(order);
  }
  const list = [...groups.values()];
  list.sort((a, b) => Date.parse(a.slotStartUtc) - Date.parse(b.slotStartUtc));
  for (const g of list) g.orders.sort((a, b) => Date.parse(a.createdUtc) - Date.parse(b.createdUtc));
  return list;
}

/**
 * Puts an order from the server (a response, a 409 body, or a hub event) into the list. An older version never
 * replaces a newer one, so a late event cannot undo a change the board already has.
 */
export function upsertOrder(orders: readonly StaffOrder[], incoming: StaffOrder): StaffOrder[] {
  const index = orders.findIndex((o) => o.id === incoming.id);
  if (index === -1) return [...orders, incoming];
  const current = orders[index];
  if (current !== undefined && current.version > incoming.version) return [...orders];
  const next = [...orders];
  next[index] = incoming;
  return next;
}

export function isFinished(status: OrderStatus): boolean {
  return status === 'Collected' || status === 'Cancelled';
}
