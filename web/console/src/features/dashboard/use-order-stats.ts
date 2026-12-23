import { useQuery } from "@tanstack/react-query";
import { orderKeys } from "@/features/orders/queries";
import { ordersService } from "@/services/orders.service";
import { formatShortDay } from "@/lib/format";
import type { OrderStatus, OrderSummary } from "@/types/api";

// There is no aggregate endpoint, so the overview reads the user's own orders in full (100 per page, newest first)
// and computes from them. Capped at 500 so a heavy account can't burn the rate limit; the UI says when it is capped.
const PAGE_SIZE = 100;
const MAX_PAGES = 5;

export interface OrderStats {
  orders: OrderSummary[];
  totalCount: number;
  capped: boolean;
}

export function useOrderStats(customerId: string | undefined, enabled: boolean) {
  return useQuery({
    queryKey: orderKeys.stats(customerId),
    enabled,
    staleTime: 60_000,
    queryFn: async ({ signal }): Promise<OrderStats> => {
      const first = await ordersService.list({ customerId, page: 1, pageSize: PAGE_SIZE }, signal);
      const orders = [...first.items];
      const pages = Math.min(first.totalPages, MAX_PAGES);
      for (let page = 2; page <= pages; page++) {
        const next = await ordersService.list({ customerId, page, pageSize: PAGE_SIZE }, signal);
        orders.push(...next.items);
      }
      return { orders, totalCount: first.totalCount, capped: first.totalCount > orders.length };
    },
  });
}

const OPEN: OrderStatus[] = ["Pending", "StockReserved", "Paid", "Shipped"];

export function summarize(orders: OrderSummary[]) {
  const byStatus = new Map<OrderStatus, number>();
  const valueByCurrency = new Map<string, number>();
  const countByCurrency = new Map<string, number>();
  for (const order of orders) {
    byStatus.set(order.status, (byStatus.get(order.status) ?? 0) + 1);
    countByCurrency.set(order.currency, (countByCurrency.get(order.currency) ?? 0) + 1);
    // Failed and cancelled orders were never (or no longer) charged, so they don't count towards value.
    if (order.status !== "Failed" && order.status !== "Cancelled") {
      valueByCurrency.set(order.currency, (valueByCurrency.get(order.currency) ?? 0) + order.totalAmount);
    }
  }
  const currencies = [...countByCurrency.entries()].sort((a, b) => b[1] - a[1]).map(([currency]) => currency);
  const primaryCurrency = currencies[0] ?? null;
  const count = (statuses: OrderStatus[]) => statuses.reduce((sum, status) => sum + (byStatus.get(status) ?? 0), 0);

  return {
    byStatus,
    open: count(OPEN),
    delivered: count(["Delivered"]),
    unsuccessful: count(["Cancelled", "Failed"]),
    primaryCurrency,
    otherCurrencies: currencies.slice(1),
    value: primaryCurrency ? (valueByCurrency.get(primaryCurrency) ?? 0) : 0,
  };
}

export interface DayBucket {
  date: Date;
  key: string;
  /** Axis label, e.g. "Dec 23": unique within any range up to a year. */
  label: string;
  orders: number;
  value: number;
}

/** Orders per local calendar day over the last `days` days (today included), in one currency for value. */
export function bucketByDay(orders: OrderSummary[], days: number, currency: string | null): DayBucket[] {
  const today = new Date();
  today.setHours(0, 0, 0, 0);
  const buckets: DayBucket[] = [];
  const index = new Map<string, DayBucket>();
  for (let offset = days - 1; offset >= 0; offset--) {
    const date = new Date(today);
    date.setDate(today.getDate() - offset);
    const key = `${date.getFullYear()}-${date.getMonth()}-${date.getDate()}`;
    const bucket = { date, key, label: formatShortDay(date), orders: 0, value: 0 };
    buckets.push(bucket);
    index.set(key, bucket);
  }
  for (const order of orders) {
    const placed = new Date(order.placedAt);
    const bucket = index.get(`${placed.getFullYear()}-${placed.getMonth()}-${placed.getDate()}`);
    if (!bucket) continue;
    bucket.orders += 1;
    if (order.currency === currency && order.status !== "Failed" && order.status !== "Cancelled") bucket.value += order.totalAmount;
  }
  return buckets;
}
