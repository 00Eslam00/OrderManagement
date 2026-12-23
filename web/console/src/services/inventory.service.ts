import type { StockItem } from "@/types/api";
import { api } from "./api/client";

// Inventory: /api/v1/stock (admin only). Reservations are driven by the order saga and deliberately not exposed.
export const inventoryService = {
  get: (productId: string, signal?: AbortSignal) => api.get<StockItem>(`/api/v1/stock/${productId}`, { signal }),

  create: (productId: string, initialQuantity: number) => api.post<void>("/api/v1/stock", { productId, initialQuantity }),

  restock: (productId: string, quantity: number) => api.post<void>(`/api/v1/stock/${productId}/restock`, { quantity }),
};
