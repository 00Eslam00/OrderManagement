import { cn } from "@/lib/utils";

/** Available vs reserved share of on-hand stock. Values are shown as text next to it, never colour alone. */
export function StockMeter({ onHand, reserved, className }: { onHand: number; reserved: number; className?: string }) {
  const reservedShare = onHand > 0 ? Math.min(1, reserved / onHand) : 0;
  const availableShare = onHand > 0 ? Math.max(0, 1 - reservedShare) : 0;
  return (
    <div className={cn("flex h-1.5 w-full gap-0.5 overflow-hidden rounded-full bg-surface-sunken", className)} aria-hidden>
      {availableShare > 0 && <div className="h-full rounded-full bg-primary" style={{ width: `${availableShare * 100}%` }} />}
      {reservedShare > 0 && <div className="h-full rounded-full bg-primary/35" style={{ width: `${reservedShare * 100}%` }} />}
    </div>
  );
}

export const LOW_STOCK_THRESHOLD = 10;
