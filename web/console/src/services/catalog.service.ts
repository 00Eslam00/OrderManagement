import type { CreateProductRequest, PagedResult, Product, UpdateProductRequest } from "@/types/api";
import { api } from "./api/client";

export interface ListProductsParams {
  search?: string;
  includeInactive?: boolean;
  page: number;
  pageSize: number;
}

// Catalog: /api/v1/products. Reads are public; writes are admin only.
export const catalogService = {
  list: ({ search, includeInactive, page, pageSize }: ListProductsParams, signal?: AbortSignal) =>
    api.get<PagedResult<Product>>("/api/v1/products", {
      query: { search: search?.trim() || undefined, includeInactive: includeInactive || undefined, page, pageSize },
      signal,
    }),

  get: (id: string, signal?: AbortSignal) => api.get<Product>(`/api/v1/products/${id}`, { signal }),

  create: (product: CreateProductRequest) => api.post<{ id: string }>("/api/v1/products", product),

  update: (id: string, product: UpdateProductRequest) => api.put<void>(`/api/v1/products/${id}`, product),

  /** Soft delete: past orders keep resolving the product. There is no reactivation endpoint. */
  deactivate: (id: string) => api.delete<void>(`/api/v1/products/${id}`),
};
