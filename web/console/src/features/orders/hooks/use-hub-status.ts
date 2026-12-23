import { useSyncExternalStore } from "react";
import { trackingHub } from "@/services/realtime/tracking-hub";

export function useHubStatus() {
  return useSyncExternalStore(trackingHub.onStatus, trackingHub.status, trackingHub.status);
}
