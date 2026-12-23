import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

/** Label/value pairs for detail panels. */
export function DetailList({ items, className }: { items: { label: string; value: ReactNode; hidden?: boolean }[]; className?: string }) {
  return (
    <dl className={cn("grid gap-3", className)}>
      {items
        .filter((item) => !item.hidden)
        .map((item) => (
          <div key={item.label} className="grid grid-cols-[120px_1fr] items-baseline gap-3 text-[13px]">
            <dt className="text-muted-foreground">{item.label}</dt>
            <dd className="min-w-0 break-words text-foreground">{item.value}</dd>
          </div>
        ))}
    </dl>
  );
}
