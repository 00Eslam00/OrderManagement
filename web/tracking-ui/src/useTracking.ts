import {
  HttpTransportType,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from "@microsoft/signalr";
import { useEffect, useState } from "react";
import {
  applyCourierMoved,
  applyOrderStatus,
  applyShipmentStatus,
  fromSnapshot,
  type CourierPositionUpdate,
  type OrderStatusUpdate,
  type ShipmentStatusUpdate,
  type Snapshot,
  type TrackingState,
} from "./tracking";

export type Connection = "connecting" | "live" | "reconnecting" | "offline";

/**
 * Follows one order live. On connect, and again after every reconnect, it asks the hub for a fresh snapshot,
 * so anything pushed while the connection was down is never lost; pushes in between are merged by event time.
 */
export function useTracking(orderId: string, token: string) {
  const [state, setState] = useState<TrackingState | null>(null);
  const [connection, setConnection] = useState<Connection>("connecting");
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let disposed = false;

    const hub: HubConnection = new HubConnectionBuilder()
      // Browsers can't put headers on a WebSocket, so the client sends ?access_token= (accepted on /hubs only).
      // WebSockets only, without the negotiate round trip: with several Tracking pods behind a Kubernetes Service,
      // negotiate and connect could land on different pods. One long-lived socket needs no sticky sessions.
      .withUrl("/hubs/tracking", {
        accessTokenFactory: () => token,
        skipNegotiation: true,
        transport: HttpTransportType.WebSockets,
      })
      .withAutomaticReconnect([0, 1000, 2000, 5000, 10000])
      .configureLogging(LogLevel.Warning)
      .build();

    hub.on("OrderStatusChanged", (u: OrderStatusUpdate) => setState((s) => (s ? applyOrderStatus(s, u) : s)));
    hub.on("ShipmentStatusChanged", (u: ShipmentStatusUpdate) => setState((s) => (s ? applyShipmentStatus(s, u) : s)));
    hub.on("CourierMoved", (u: CourierPositionUpdate) => setState((s) => (s ? applyCourierMoved(s, u) : s)));

    // A just-placed order reaches Tracking via Kafka a moment later, so "not found" is retried briefly.
    const track = async () => {
      for (let attempt = 0; attempt < 20 && !disposed; attempt++) {
        try {
          const snapshot = await hub.invoke<Snapshot>("Track", orderId);
          if (!disposed) {
            setState(fromSnapshot(snapshot));
            setError(null);
          }
          return;
        } catch {
          await new Promise((resolve) => setTimeout(resolve, 500));
        }
      }
      if (!disposed) setError("This order can't be tracked (yet). Check the order id, or try again in a moment.");
    };

    hub.onreconnecting(() => setConnection("reconnecting"));
    hub.onreconnected(async () => {
      setConnection("live");
      await track(); // resync: groups are per connection, and updates may have been missed
    });
    hub.onclose(() => !disposed && setConnection("offline"));

    hub
      .start()
      .then(async () => {
        if (disposed) return;
        setConnection("live");
        await track();
      })
      .catch((e: unknown) => {
        if (!disposed) {
          setConnection("offline");
          setError(e instanceof Error ? e.message : "Could not connect to live tracking.");
        }
      });

    return () => {
      disposed = true;
      if (hub.state !== HubConnectionState.Disconnected) void hub.stop();
    };
  }, [orderId, token]);

  return { state, connection, error };
}
