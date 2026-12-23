import { Ban, CheckCircle2, CircleDashed, CreditCard, MapPin, PackageCheck, PackageOpen, Truck, XCircle, type LucideIcon } from "lucide-react";
import { formatDate, formatTime } from "@/lib/format";
import { cn } from "@/lib/utils";
import { orderStatusMeta, shipmentStatusMeta } from "../lib/order-status";
import type { TimelineEntry } from "../lib/tracking";

const ICONS: Record<string, LucideIcon> = {
  "Order:Pending": CircleDashed,
  "Order:StockReserved": PackageCheck,
  "Order:Paid": CreditCard,
  "Order:Shipped": Truck,
  "Order:Delivered": CheckCircle2,
  "Order:Cancelled": Ban,
  "Order:Failed": XCircle,
  "Shipment:Created": PackageOpen,
  "Shipment:PickedUp": Truck,
  "Shipment:InTransit": MapPin,
  "Shipment:Delivered": CheckCircle2,
};

const LABELS: Record<string, string> = {
  "Order:Pending": "Order placed",
  "Shipment:Created": "Shipping label created",
};

/** Order and parcel events from the Tracking projection, newest first. */
export function OrderTimeline({ history, reason }: { history: TimelineEntry[]; reason?: string | null }) {
  const entries = [...history].sort((a, b) => Date.parse(b.at) - Date.parse(a.at));

  return (
    <ol className="relative" aria-label="Order history">
      {entries.map((entry, index) => {
        const key = `${entry.kind}:${entry.status}`;
        const Icon = ICONS[key] ?? CircleDashed;
        const label =
          LABELS[key] ?? (entry.kind === "Order" ? orderStatusMeta(entry.status).label : `Parcel ${shipmentStatusMeta(entry.status).label.toLowerCase()}`);
        const latest = index === 0;
        const failed = key === "Order:Failed";
        const ended = failed || key === "Order:Cancelled";
        return (
          <li key={key} className="relative flex gap-3 pb-5 last:pb-0">
            {index < entries.length - 1 && <span className="absolute start-[13px] top-7 bottom-0 w-px bg-border" aria-hidden />}
            <span
              className={cn(
                "relative z-10 flex size-[27px] shrink-0 items-center justify-center rounded-full border",
                latest && !ended && "border-primary/30 bg-primary-soft text-primary",
                latest && failed && "border-danger/30 bg-danger-soft text-danger-soft-foreground",
                (!latest || (ended && !failed)) && "border-border bg-surface text-muted-foreground",
              )}
            >
              <Icon className="size-3.5" aria-hidden />
            </span>
            <div className="min-w-0 flex-1 pt-0.5">
              <p className={cn("text-[13px]", latest ? "font-semibold text-foreground" : "font-medium text-foreground")}>{label}</p>
              {ended && reason && <p className="mt-0.5 text-[13px] text-muted-foreground">{reason}</p>}
              <p className="mt-0.5 text-xs text-muted-foreground tabular">
                <time dateTime={entry.at}>
                  {formatDate(entry.at)} · {formatTime(entry.at)}
                </time>
              </p>
            </div>
          </li>
        );
      })}
    </ol>
  );
}
