import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { isApiError } from "@/services/api/errors";
import { inventoryService } from "@/services/inventory.service";

export const stockKeys = {
  all: ["stock"] as const,
  item: (productId: string) => [...stockKeys.all, productId.toLowerCase()] as const,
};

/** null means the product's stock isn't tracked yet (404 Stock.NotFound). */
export function useStock(productId: string, enabled = true) {
  return useQuery({
    queryKey: stockKeys.item(productId),
    queryFn: async ({ signal }) => {
      try {
        return await inventoryService.get(productId, signal);
      } catch (error) {
        if (isApiError(error) && error.isNotFound) return null;
        throw error;
      }
    },
    enabled,
    staleTime: 30_000,
  });
}

export function useRestock(productId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (quantity: number) => inventoryService.restock(productId, quantity),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: stockKeys.item(productId) }),
  });
}

export function useCreateStock(productId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (initialQuantity: number) => inventoryService.create(productId, initialQuantity),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: stockKeys.item(productId) }),
  });
}
