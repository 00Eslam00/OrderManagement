import type { HubConnection } from "@microsoft/signalr";
import { hubUrl } from "@/config/env";
import { getAccessToken, session } from "@/features/auth/session";
import type {
  CourierPositionUpdate,
  OrderStatusUpdate,
  ShipmentStatusUpdate,
  Snapshot,
} from "@/features/orders/lib/tracking";

/**
 * One SignalR connection to Tracking's hub (/hubs/tracking, through the gateway) shared by the whole app.
 *
 * Screens subscribe per order; the first subscriber triggers Track(orderId) (join the order's group and get a
 * snapshot), the last one Untrack. After a reconnect every tracked order is re-tracked, so each subscriber receives
 * a fresh snapshot and nothing pushed while offline is lost. Pushes are at-least-once and may arrive out of order;
 * subscribers apply them by event time (see features/orders/lib/tracking.ts).
 */

export type HubStatus = "idle" | "connecting" | "live" | "reconnecting" | "offline";

export interface TrackingHandlers {
  onSnapshot?: (snapshot: Snapshot) => void;
  onOrderStatus?: (update: OrderStatusUpdate) => void;
  onShipmentStatus?: (update: ShipmentStatusUpdate) => void;
  onCourierMoved?: (update: CourierPositionUpdate) => void;
  /** Tracking doesn't know the order (yet), or it isn't visible to this user. */
  onUnavailable?: () => void;
}

interface Subscription {
  handlers: Set<TrackingHandlers>;
  /** How many times to retry "not found": a just-placed order reaches Tracking via Kafka a moment later. */
  attempts: number;
  generation: number;
}

const subscriptions = new Map<string, Subscription>();
let connection: HubConnection | null = null;
let starting: Promise<void> | null = null;
let status: HubStatus = "idle";
let idleTimer: ReturnType<typeof setTimeout> | null = null;
const statusListeners = new Set<() => void>();

function setStatus(next: HubStatus) {
  if (status === next) return;
  status = next;
  statusListeners.forEach((listener) => listener());
}

function dispatch<K extends keyof TrackingHandlers>(orderId: string, key: K, payload: Parameters<NonNullable<TrackingHandlers[K]>>[0]) {
  const subscription = subscriptions.get(orderId.toLowerCase());
  subscription?.handlers.forEach((handlers) => (handlers[key] as ((p: typeof payload) => void) | undefined)?.(payload));
}

// The SignalR client loads on first use, keeping it out of the initial bundle.
const CONNECTED = "Connected";

async function build(): Promise<HubConnection> {
  const { HubConnectionBuilder, HttpTransportType, LogLevel } = await import("@microsoft/signalr");
  const hub = new HubConnectionBuilder()
    // Browsers can't put headers on a WebSocket, so the token goes as ?access_token= (accepted on /hubs only).
    // WebSockets only, without the negotiate round trip: with several Tracking instances behind the gateway,
    // negotiate and connect could land on different ones. One long-lived socket needs no sticky sessions.
    .withUrl(hubUrl("/hubs/tracking"), {
      accessTokenFactory: () => getAccessToken() ?? "",
      skipNegotiation: true,
      transport: HttpTransportType.WebSockets,
    })
    .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 20000])
    .configureLogging(LogLevel.None)
    .build();

  hub.on("OrderStatusChanged", (u: OrderStatusUpdate) => dispatch(u.orderId, "onOrderStatus", u));
  hub.on("ShipmentStatusChanged", (u: ShipmentStatusUpdate) => dispatch(u.orderId, "onShipmentStatus", u));
  hub.on("CourierMoved", (u: CourierPositionUpdate) => dispatch(u.orderId, "onCourierMoved", u));

  hub.onreconnecting(() => setStatus("reconnecting"));
  hub.onreconnected(() => {
    setStatus("live");
    // Groups are per connection: re-join every order and resync from a fresh snapshot.
    subscriptions.forEach((_, orderId) => void track(orderId));
  });
  hub.onclose(() => {
    connection = null;
    setStatus(subscriptions.size > 0 ? "offline" : "idle");
  });

  return hub;
}

function ensureConnected(): Promise<void> {
  if (connection?.state === CONNECTED) return Promise.resolve();
  if (starting) return starting;
  if (!getAccessToken()) {
    setStatus("offline");
    return Promise.reject(new Error("Not signed in"));
  }

  setStatus("connecting");
  starting = (async () => {
    connection ??= await build();
    await connection.start();
  })()
    .then(() => setStatus("live"))
    .catch((error: unknown) => {
      connection = null;
      setStatus("offline");
      throw error;
    })
    .finally(() => {
      starting = null;
    });
  return starting;
}

async function track(orderId: string) {
  const subscription = subscriptions.get(orderId);
  if (!subscription) return;
  const generation = ++subscription.generation;

  try {
    await ensureConnected();
  } catch {
    return; // status is "offline"; screens fall back to polling
  }

  for (let attempt = 0; attempt < subscription.attempts; attempt++) {
    // A newer Track for this order (resubscribe, reconnect) supersedes this one.
    if (subscriptions.get(orderId) !== subscription || subscription.generation !== generation) return;
    try {
      const snapshot = await connection!.invoke<Snapshot>("Track", orderId);
      dispatch(orderId, "onSnapshot", snapshot);
      return;
    } catch {
      if (connection?.state !== CONNECTED) return; // the reconnect handler retracks
      await new Promise((resolve) => setTimeout(resolve, 750));
    }
  }

  if (subscriptions.get(orderId) === subscription) dispatch(orderId, "onUnavailable", undefined as never);
}

function scheduleIdleStop() {
  if (idleTimer) clearTimeout(idleTimer);
  idleTimer = setTimeout(() => {
    if (subscriptions.size === 0 && connection) void connection.stop();
  }, 30_000);
}

export const trackingHub = {
  /** Follow an order live. Returns the unsubscribe function. */
  subscribe(rawOrderId: string, handlers: TrackingHandlers, options: { attempts?: number } = {}): () => void {
    const orderId = rawOrderId.toLowerCase();
    const attempts = options.attempts ?? 3;
    if (idleTimer) clearTimeout(idleTimer);

    let subscription = subscriptions.get(orderId);
    if (!subscription) {
      subscription = { handlers: new Set(), attempts, generation: 0 };
      subscriptions.set(orderId, subscription);
      subscription.handlers.add(handlers);
      void track(orderId);
    } else {
      subscription.attempts = Math.max(subscription.attempts, attempts);
      subscription.handlers.add(handlers);
      // A late subscriber still needs a snapshot of its own.
      if (handlers.onSnapshot && connection?.state === CONNECTED) {
        void connection
          .invoke<Snapshot>("Track", orderId)
          .then((snapshot) => handlers.onSnapshot?.(snapshot))
          .catch(() => handlers.onUnavailable?.());
      }
    }

    return () => {
      const current = subscriptions.get(orderId);
      if (!current) return;
      current.handlers.delete(handlers);
      if (current.handlers.size === 0) {
        subscriptions.delete(orderId);
        if (connection?.state === CONNECTED) void connection.invoke("Untrack", orderId).catch(() => undefined);
        scheduleIdleStop();
      }
    };
  },

  status: () => status,

  onStatus(listener: () => void) {
    statusListeners.add(listener);
    return () => void statusListeners.delete(listener);
  },

  /** Manual retry after the automatic reconnect gave up. */
  reconnect() {
    subscriptions.forEach((_, orderId) => void track(orderId));
  },
};

// A new user must never inherit the previous user's connection or groups.
session.onEnd(() => {
  subscriptions.clear();
  void connection?.stop();
  connection = null;
  setStatus("idle");
});
