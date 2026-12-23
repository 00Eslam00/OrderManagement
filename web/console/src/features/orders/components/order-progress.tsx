import { Check, X } from "lucide-react";
import { cn } from "@/lib/utils";
import type { OrderStatus } from "@/types/api";
import { FULFILLMENT_STEPS, orderStatusMeta } from "../lib/order-status";
import type { TimelineEntry } from "../lib/tracking";

/**
 * The fulfillment path as a stepper. Cancelled and Failed orders stop at the last step they reached, which is read
 * from the tracking timeline when it is available.
 */
export function OrderProgress({ status, history }: { status: OrderStatus; history: TimelineEntry[] | undefined }) {
  const ended = status === "Cancelled" || status === "Failed";
  const reached = new Set(history?.filter((h) => h.kind === "Order").map((h) => h.status));
  const currentIndex = ended
    ? Math.max(0, ...FULFILLMENT_STEPS.map((step, index) => (reached.has(step) ? index : 0)))
    : FULFILLMENT_STEPS.indexOf(status);

  const stepLabel = orderStatusMeta(FULFILLMENT_STEPS[currentIndex] ?? status).label;

  return (
    <>
    <ol className="grid grid-cols-5 gap-2" aria-label="Fulfillment progress">
      {FULFILLMENT_STEPS.map((step, index) => {
        const done = index < currentIndex || (index === currentIndex && (status === "Delivered" || ended));
        const current = index === currentIndex && !ended && status !== "Delivered";
        const stoppedHere = ended && index === currentIndex;
        return (
          <li key={step} className="min-w-0" aria-current={current ? "step" : undefined}>
            <div
              className={cn(
                "h-1.5 rounded-full transition-colors duration-500",
                done && !stoppedHere && "bg-primary",
                current && "bg-gradient-to-r from-primary to-primary/30",
                stoppedHere && (status === "Failed" ? "bg-danger" : "bg-border-strong"),
                !done && !current && !stoppedHere && "bg-surface-sunken",
              )}
            />
            <div className="mt-2 hidden items-center gap-1.5 sm:flex">
              {stoppedHere ? (
                <X className={cn("size-3.5 shrink-0", status === "Failed" ? "text-danger" : "text-muted-foreground")} aria-hidden />
              ) : done ? (
                <Check className="size-3.5 shrink-0 text-primary" aria-hidden />
              ) : current ? (
                <span className="relative flex size-2 shrink-0" aria-hidden>
                  <span className="absolute inline-flex size-full animate-ping rounded-full bg-primary/50" />
                  <span className="relative inline-flex size-2 rounded-full bg-primary" />
                </span>
              ) : null}
              <span
                className={cn(
                  "truncate text-xs",
                  done || current ? "font-medium text-foreground" : "text-subtle-foreground",
                )}
              >
                {orderStatusMeta(step).label}
              </span>
            </div>
          </li>
        );
      })}
    </ol>
    {/* Narrow screens: five labels don't fit, so one line states where the order is. */}
    <p className="mt-2 text-xs font-medium text-foreground sm:hidden">
      Step {currentIndex + 1} of {FULFILLMENT_STEPS.length} · {stepLabel}
      {ended && <span className="text-muted-foreground"> · {orderStatusMeta(status).label}</span>}
    </p>
    </>
  );
}
