import { keepPreviousData, queryOptions, useMutation, useQuery, useQueryClient, type UseQueryOptions } from "@tanstack/react-query";
import { toast } from "sonner";
import { describeError, isApiError } from "@/services/api/errors";
import { paymentsService, shipmentsService } from "@/services/fulfillment.service";
import { ordersService, type ListOrdersParams } from "@/services/orders.service";
import type { OrderDetails, OrderSummary, PagedResult, PlaceOrderRequest } from "@/types/api";

export const orderKeys = {
  all: ["orders"] as const,
  lists: () => [...orderKeys.all, "list"] as const,
  list: (params: ListOrdersParams) => [...orderKeys.lists(), params] as const,
  stats: (customerId: string | undefined) => [...orderKeys.all, "stats", customerId ?? "me"] as const,
  detail: (id: string) => [...orderKeys.all, "detail", id.toLowerCase()] as const,
  payment: (id: string) => [...orderKeys.all, "payment", id.toLowerCase()] as const,
  shipment: (id: string) => [...orderKeys.all, "shipment", id.toLowerCase()] as const,
};

/** 404 here means "not created yet" (or not yours), which is a state, not an error. */
async function orNull<T>(load: Promise<T>): Promise<T | null> {
  try {
    return await load;
  } catch (error) {
    if (isApiError(error) && error.isNotFound) return null;
    throw error;
  }
}

export const orderListQuery = (params: ListOrdersParams) =>
  queryOptions({
    queryKey: orderKeys.list(params),
    queryFn: ({ signal }) => ordersService.list(params, signal),
    placeholderData: keepPreviousData,
  });

export function useOrders(params: ListOrdersParams, enabled = true) {
  return useQuery({ ...orderListQuery(params), enabled });
}

export function useOrder(id: string, options: { refetchInterval?: UseQueryOptions<OrderDetails>["refetchInterval"] } = {}) {
  return useQuery({
    queryKey: orderKeys.detail(id),
    queryFn: ({ signal }) => ordersService.get(id, signal),
    refetchInterval: options.refetchInterval,
  });
}

export function usePayment(orderId: string, enabled: boolean) {
  return useQuery({
    queryKey: orderKeys.payment(orderId),
    queryFn: ({ signal }) => orNull(paymentsService.getForOrder(orderId, signal)),
    enabled,
  });
}

export function useShipment(orderId: string, enabled: boolean) {
  return useQuery({
    queryKey: orderKeys.shipment(orderId),
    queryFn: ({ signal }) => orNull(shipmentsService.getForOrder(orderId, signal)),
    enabled,
  });
}

export function usePlaceOrder() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ order, idempotencyKey }: { order: PlaceOrderRequest; idempotencyKey: string }) =>
      ordersService.place(order, idempotencyKey),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: orderKeys.lists() });
      void queryClient.invalidateQueries({ queryKey: [...orderKeys.all, "stats"] });
    },
  });
}

export function useCancelOrder(orderId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (reason: string) => ordersService.cancel(orderId, reason),
    onSuccess: () => toast.success("Order cancelled", { description: "Reserved stock is released and any payment refunded." }),
    onError: (error) => {
      if (isApiError(error) && error.code === "Order.InvalidTransition") {
        toast.error("This order can no longer be cancelled", { description: describeError(error) });
      }
    },
    onSettled: () => {
      // Either way the order may have moved on (the saga runs concurrently): show what the server says now.
      void queryClient.invalidateQueries({ queryKey: orderKeys.detail(orderId) });
      void queryClient.invalidateQueries({ queryKey: orderKeys.lists() });
      void queryClient.invalidateQueries({ queryKey: [...orderKeys.all, "stats"] });
      void queryClient.invalidateQueries({ queryKey: orderKeys.payment(orderId) });
    },
  });
}

/** Applies a live status push to every cached copy of the order, without a refetch. */
export function applyLiveStatus(
  queryClient: ReturnType<typeof useQueryClient>,
  update: { orderId: string; status: string; reason: string | null; at: string },
) {
  const id = update.orderId.toLowerCase();
  queryClient.setQueriesData<PagedResult<OrderSummary>>({ queryKey: orderKeys.lists() }, (page) => {
    if (!page) return page;
    let changed = false;
    const items = page.items.map((item) => {
      if (item.id.toLowerCase() !== id || Date.parse(update.at) <= Date.parse(item.updatedAt)) return item;
      changed = true;
      return { ...item, status: update.status as OrderSummary["status"], updatedAt: update.at };
    });
    return changed ? { ...page, items } : page;
  });
  queryClient.setQueryData<OrderDetails>(orderKeys.detail(id), (order) =>
    order && Date.parse(update.at) > Date.parse(order.updatedAt)
      ? { ...order, status: update.status as OrderDetails["status"], statusReason: update.reason, updatedAt: update.at }
      : order,
  );
}
