import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { OrderStatusBadge } from "@/features/orders/components/status-badge";
import { ORDER_STATUSES } from "@/features/orders/lib/order-status";
import { formatNumber, formatPercent } from "@/lib/format";
import type { OrderStatus } from "@/types/api";

/**
 * Orders by status as labelled bars. Every bar uses one ink: the status is identified by its badge (icon + text),
 * so colour never carries the meaning and no status hue is reused as a series colour.
 */
export function StatusBreakdown({ byStatus, total }: { byStatus: Map<OrderStatus, number>; total: number }) {
  const max = Math.max(1, ...byStatus.values());
  return (
    <Card>
      <CardHeader title="By status" description={`${formatNumber(total)} order${total === 1 ? "" : "s"}`} />
      <CardBody>
        <ul className="flex flex-col gap-3">
          {ORDER_STATUSES.map((status) => {
            const count = byStatus.get(status) ?? 0;
            return (
              <li key={status} className="grid grid-cols-[124px_1fr_auto] items-center gap-3">
                <span>
                  <OrderStatusBadge status={status} />
                </span>
                <span className="h-2 overflow-hidden rounded-full bg-surface-sunken" aria-hidden>
                  <span className="block h-full rounded-full bg-[var(--chart-1)]" style={{ width: `${(count / max) * 100}%`, opacity: count ? 1 : 0 }} />
                </span>
                <span className="w-20 text-end text-[13px] tabular">
                  <span className="font-medium text-foreground">{formatNumber(count)}</span>
                  <span className="ms-1.5 text-xs text-muted-foreground">{total ? formatPercent(count / total) : "–"}</span>
                </span>
              </li>
            );
          })}
        </ul>
      </CardBody>
    </Card>
  );
}
