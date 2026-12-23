import { Ban, CheckCircle2, CircleDashed, CreditCard, PackageCheck, Truck, XCircle, type LucideIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Tooltip } from "@/components/ui/tooltip";
import type { OrderStatus } from "@/types/api";
import { orderStatusMeta, paymentStatusMeta, shipmentStatusMeta } from "../lib/order-status";

// Status is never colour alone: every badge has an icon and a label.
const ORDER_ICONS: Record<OrderStatus, LucideIcon> = {
  Pending: CircleDashed,
  StockReserved: PackageCheck,
  Paid: CreditCard,
  Shipped: Truck,
  Delivered: CheckCircle2,
  Cancelled: Ban,
  Failed: XCircle,
};

export function OrderStatusBadge({ status, withTooltip }: { status: string; withTooltip?: boolean }) {
  const meta = orderStatusMeta(status);
  const Icon = ORDER_ICONS[status as OrderStatus] ?? CircleDashed;
  const badge = (
    <Badge tone={meta.tone}>
      <Icon className="size-3" aria-hidden />
      {meta.label}
    </Badge>
  );
  return withTooltip ? <Tooltip content={meta.description}>{badge}</Tooltip> : badge;
}

export function PaymentStatusBadge({ status }: { status: string }) {
  const meta = paymentStatusMeta(status);
  return (
    <Badge tone={meta.tone}>
      <CreditCard className="size-3" aria-hidden />
      {meta.label}
    </Badge>
  );
}

export function ShipmentStatusBadge({ status }: { status: string }) {
  const meta = shipmentStatusMeta(status);
  return (
    <Badge tone={meta.tone}>
      <Truck className="size-3" aria-hidden />
      {meta.label}
    </Badge>
  );
}
