import type { Payment, Shipment } from "@/types/api";
import type { Snapshot } from "@/features/orders/lib/tracking";
import { api } from "./api/client";

// Payment, Shipping and Tracking each expose one read per order. A 404 means "not yet" (or not yours).
export const paymentsService = {
  getForOrder: (orderId: string, signal?: AbortSignal) => api.get<Payment>(`/api/v1/payments/${orderId}`, { signal }),
};

export const shipmentsService = {
  getForOrder: (orderId: string, signal?: AbortSignal) => api.get<Shipment>(`/api/v1/shipments/${orderId}`, { signal }),
};

export const trackingService = {
  snapshot: (orderId: string, signal?: AbortSignal) => api.get<Snapshot>(`/api/v1/tracking/${orderId}`, { signal }),
};
