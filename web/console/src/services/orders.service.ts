import type { OrderDetails, OrderSummary, PagedResult, PlaceOrderRequest } from "@/types/api";
import { api } from "./api/client";

export interface ListOrdersParams {
  /** Required for staff; customers omit it to list their own. */
  customerId?: string;
  page: number;
  pageSize: number;
}

// Ordering: /api/v1/orders
export const ordersService = {
  list: ({ customerId, page, pageSize }: ListOrdersParams, signal?: AbortSignal) =>
    api.get<PagedResult<OrderSummary>>("/api/v1/orders", { query: { customerId, page, pageSize }, signal }),

  get: (id: string, signal?: AbortSignal) => api.get<OrderDetails>(`/api/v1/orders/${id}`, { signal }),

  /** The Idempotency-Key makes a retried or double-submitted placement return the original order. */
  place: (order: PlaceOrderRequest, idempotencyKey: string) =>
    api.post<{ id: string }>("/api/v1/orders", order, { headers: { "Idempotency-Key": idempotencyKey } }),

  cancel: (id: string, reason: string) => api.post<void>(`/api/v1/orders/${id}/cancel`, { reason }),
};
