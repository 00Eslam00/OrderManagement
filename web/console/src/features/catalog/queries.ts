import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { catalogService, type ListProductsParams } from "@/services/catalog.service";
import type { CreateProductRequest, UpdateProductRequest } from "@/types/api";

export const productKeys = {
  all: ["products"] as const,
  lists: () => [...productKeys.all, "list"] as const,
  list: (params: ListProductsParams) => [...productKeys.lists(), params] as const,
  detail: (id: string) => [...productKeys.all, "detail", id.toLowerCase()] as const,
  counts: () => [...productKeys.all, "counts"] as const,
};

export function useProducts(params: ListProductsParams, enabled = true) {
  return useQuery({
    queryKey: productKeys.list(params),
    queryFn: ({ signal }) => catalogService.list(params, signal),
    placeholderData: keepPreviousData,
    enabled,
  });
}

export function useProduct(id: string, enabled = true) {
  return useQuery({ queryKey: productKeys.detail(id), queryFn: ({ signal }) => catalogService.get(id, signal), enabled });
}

/** Catalog size from two one-row pages: totalCount with and without inactive products. */
export function useCatalogCounts() {
  return useQuery({
    queryKey: productKeys.counts(),
    queryFn: async ({ signal }) => {
      const [active, all] = await Promise.all([
        catalogService.list({ page: 1, pageSize: 1 }, signal),
        catalogService.list({ page: 1, pageSize: 1, includeInactive: true }, signal),
      ]);
      return { active: active.totalCount, inactive: all.totalCount - active.totalCount };
    },
    staleTime: 60_000,
  });
}

function useInvalidateProducts() {
  const queryClient = useQueryClient();
  return (id?: string) => {
    void queryClient.invalidateQueries({ queryKey: productKeys.lists() });
    void queryClient.invalidateQueries({ queryKey: productKeys.counts() });
    if (id) void queryClient.invalidateQueries({ queryKey: productKeys.detail(id) });
  };
}

export function useCreateProduct() {
  const invalidate = useInvalidateProducts();
  return useMutation({ mutationFn: (product: CreateProductRequest) => catalogService.create(product), onSuccess: () => invalidate() });
}

export function useUpdateProduct(id: string) {
  const invalidate = useInvalidateProducts();
  return useMutation({ mutationFn: (product: UpdateProductRequest) => catalogService.update(id, product), onSuccess: () => invalidate(id) });
}

export function useDeactivateProduct() {
  const invalidate = useInvalidateProducts();
  return useMutation({ mutationFn: (id: string) => catalogService.deactivate(id), onSuccess: (_, id) => invalidate(id) });
}
