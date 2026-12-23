import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { trackingHub } from "@/services/realtime/tracking-hub";
import {
  applyCourierMoved,
  applyOrderStatus,
  applyShipmentStatus,
  fromSnapshot,
  type TrackingState,
} from "../lib/tracking";
import type { OrderDetails } from "@/types/api";
import { applyLiveStatus, orderKeys } from "../queries";

/**
 * Follows one order live: the tracking snapshot (timeline, courier position) plus every push, merged by event time.
 * Status pushes also update the cached order and refresh its payment and shipment, which change with the status.
 */
export function useOrderTracking(orderId: string, enabled = true) {
  const queryClient = useQueryClient();
  const [state, setState] = useState<TrackingState | null>(null);
  const [unavailableFor, setUnavailableFor] = useState<string | null>(null);
  const key = orderId.toLowerCase();
  const refreshTimer = useRef<ReturnType<typeof setTimeout> | null>(null);

  useEffect(() => {
    if (!enabled) return;

    // Payment and shipment rows are written just before the status event; refresh them shortly after it.
    const refreshFulfillment = () => {
      if (refreshTimer.current) clearTimeout(refreshTimer.current);
      refreshTimer.current = setTimeout(() => {
        void queryClient.invalidateQueries({ queryKey: orderKeys.payment(orderId) });
        void queryClient.invalidateQueries({ queryKey: orderKeys.shipment(orderId) });
      }, 400);
    };

    const unsubscribe = trackingHub.subscribe(
      orderId,
      {
        onSnapshot: (snapshot) => {
          setUnavailableFor(null);
          setState((previous) => {
            const next = fromSnapshot(snapshot);
            // Keep the route drawn so far across a resync.
            return previous && previous.orderId === next.orderId && previous.path.length > next.path.length
              ? { ...next, path: previous.path }
              : next;
          });
          // A snapshot (first subscribe, or a resync after reconnecting) can carry changes that happened before we
          // were listening, e.g. an order that failed within a second of being placed. If it disagrees with the
          // cached order, the cache is stale: reload the order and everything that changes with its status.
          const cached = queryClient.getQueryData<OrderDetails>(orderKeys.detail(orderId));
          if (snapshot.status && cached && cached.status !== snapshot.status) {
            void queryClient.invalidateQueries({ queryKey: orderKeys.detail(orderId) });
            void queryClient.invalidateQueries({ queryKey: orderKeys.lists() });
            refreshFulfillment();
          }
        },
        onOrderStatus: (update) => {
          setState((s) => (s ? applyOrderStatus(s, update) : s));
          applyLiveStatus(queryClient, update);
          void queryClient.invalidateQueries({ queryKey: orderKeys.detail(orderId) });
          void queryClient.invalidateQueries({ queryKey: orderKeys.lists() });
          refreshFulfillment();
        },
        onShipmentStatus: (update) => {
          setState((s) => (s ? applyShipmentStatus(s, update) : s));
          refreshFulfillment();
        },
        onCourierMoved: (update) => setState((s) => (s ? applyCourierMoved(s, update) : s)),
        onUnavailable: () => setUnavailableFor(key),
      },
      { attempts: 20 },
    );

    return () => {
      unsubscribe();
      if (refreshTimer.current) clearTimeout(refreshTimer.current);
    };
  }, [orderId, key, enabled, queryClient]);

  // Keyed by order: after navigating to another order, the previous one's tracking is never shown.
  const tracking = state && state.orderId.toLowerCase() === key ? state : null;
  return { tracking, unavailable: unavailableFor === key };
}
