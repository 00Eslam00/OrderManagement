// Client-side tracking state. Pushes are at-least-once and may arrive out of order, exactly like the events the
// server projects, so every update is applied by event time: newer facts win, older ones only fill in the
// timeline, and repeats change nothing (the same object is returned, so React skips the re-render).

export interface TimelineEntry {
  kind: "Order" | "Shipment" | string;
  status: string;
  at: string;
}

/** What the hub's Track() and GET /api/v1/tracking/{id} return. */
export interface Snapshot {
  orderId: string;
  status: string | null;
  statusReason: string | null;
  trackingNumber: string | null;
  shipmentStatus: string | null;
  latitude: number | null;
  longitude: number | null;
  progress: number | null;
  locationAt: string | null;
  history: TimelineEntry[];
}

export interface OrderStatusUpdate {
  orderId: string;
  status: string;
  reason: string | null;
  at: string;
}

export interface ShipmentStatusUpdate {
  orderId: string;
  trackingNumber: string;
  status: string;
  at: string;
}

export interface CourierPositionUpdate {
  orderId: string;
  latitude: number;
  longitude: number;
  progress: number;
  at: string;
}

export interface TrackingState extends Snapshot {
  statusAt: string | null;
  shipmentStatusAt: string | null;
  /** Courier positions seen so far, oldest first, for drawing the route. */
  path: [number, number][];
}

const time = (iso: string | null) => (iso ? Date.parse(iso) : Number.NEGATIVE_INFINITY);

const latestOf = (history: TimelineEntry[], kind: string) =>
  history.filter((h) => h.kind === kind).reduce<string | null>((latest, h) => (time(h.at) > time(latest) ? h.at : latest), null);

function withEntry(history: TimelineEntry[], entry: TimelineEntry): TimelineEntry[] {
  if (history.some((h) => h.kind === entry.kind && h.status === entry.status)) {
    return history;
  }

  return [...history, entry].sort((a, b) => time(a.at) - time(b.at));
}

export function fromSnapshot(snapshot: Snapshot): TrackingState {
  const history = [...snapshot.history].sort((a, b) => time(a.at) - time(b.at));
  return {
    ...snapshot,
    history,
    statusAt: latestOf(history, "Order"),
    shipmentStatusAt: latestOf(history, "Shipment"),
    path: snapshot.latitude !== null && snapshot.longitude !== null ? [[snapshot.latitude, snapshot.longitude]] : [],
  };
}

export function applyOrderStatus(state: TrackingState, update: OrderStatusUpdate): TrackingState {
  if (update.orderId !== state.orderId) {
    return state;
  }

  const history = withEntry(state.history, { kind: "Order", status: update.status, at: update.at });
  if (time(update.at) <= time(state.statusAt)) {
    return history === state.history ? state : { ...state, history };
  }

  return { ...state, history, status: update.status, statusReason: update.reason, statusAt: update.at };
}

export function applyShipmentStatus(state: TrackingState, update: ShipmentStatusUpdate): TrackingState {
  if (update.orderId !== state.orderId) {
    return state;
  }

  const history = withEntry(state.history, { kind: "Shipment", status: update.status, at: update.at });
  const trackingNumber = state.trackingNumber ?? update.trackingNumber;
  if (time(update.at) <= time(state.shipmentStatusAt)) {
    return history === state.history ? state : { ...state, history, trackingNumber };
  }

  return { ...state, history, trackingNumber, shipmentStatus: update.status, shipmentStatusAt: update.at };
}

export function applyCourierMoved(state: TrackingState, update: CourierPositionUpdate): TrackingState {
  if (update.orderId !== state.orderId || time(update.at) <= time(state.locationAt)) {
    return state;
  }

  return {
    ...state,
    latitude: update.latitude,
    longitude: update.longitude,
    progress: update.progress,
    locationAt: update.at,
    path: [...state.path, [update.latitude, update.longitude]],
  };
}
