import { useQueryClient } from "@tanstack/react-query";
import { useEffect } from "react";
import { trackingHub } from "@/services/realtime/tracking-hub";
import type { OrderSummary } from "@/types/api";
import { isInProgress } from "../lib/order-status";
import { applyLiveStatus, orderKeys } from "../queries";

/**
 * Keeps the visible rows of an orders table live: every unfinished order on screen is tracked over the shared hub
 * and its status updated in the cache as pushes arrive. Finished orders can't change, so they aren't tracked.
 */
export function useLiveOrders(orders: OrderSummary[] | undefined) {
  const queryClient = useQueryClient();
  const ids = (orders ?? [])
    .filter((order) => isInProgress(order.status))
    .map((order) => order.id)
    .sort()
    .join(",");

  useEffect(() => {
    if (!ids) return;
    const unsubscribers = ids.split(",").map((orderId) =>
      trackingHub.subscribe(orderId, {
        onSnapshot: (snapshot) => {
          const latest = [...snapshot.history].filter((h) => h.kind === "Order").sort((a, b) => Date.parse(b.at) - Date.parse(a.at))[0];
          if (snapshot.status && latest) {
            applyLiveStatus(queryClient, { orderId, status: snapshot.status, reason: snapshot.statusReason, at: latest.at });
          }
        },
        onOrderStatus: (update) => {
          applyLiveStatus(queryClient, update);
          if (!isInProgress(update.status as OrderSummary["status"])) {
            void queryClient.invalidateQueries({ queryKey: [...orderKeys.all, "stats"] });
          }
        },
      }),
    );
    return () => unsubscribers.forEach((unsubscribe) => unsubscribe());
  }, [ids, queryClient]);
}
