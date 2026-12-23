import { Tooltip } from "@/components/ui/tooltip";
import { cn } from "@/lib/utils";
import { useHubStatus } from "../hooks/use-hub-status";

const LABELS = {
  idle: null,
  connecting: { text: "Connecting", tip: "Connecting to live updates…", dot: "bg-amber-400" },
  live: { text: "Live", tip: "Order changes appear as they happen.", dot: "bg-emerald-500" },
  reconnecting: { text: "Reconnecting", tip: "Connection lost; reconnecting. Nothing is missed: the latest state is reloaded.", dot: "bg-amber-400" },
  offline: { text: "Offline", tip: "Live updates are unavailable. Pages refresh periodically instead.", dot: "bg-subtle-foreground" },
} as const;

/** Connection state of the shared live-tracking hub, announced politely to screen readers. */
export function LiveIndicator({ className }: { className?: string }) {
  const status = useHubStatus();
  const label = LABELS[status];
  if (!label) return null;

  return (
    <Tooltip content={label.tip}>
      <span
        role="status"
        aria-live="polite"
        className={cn("hidden items-center gap-1.5 rounded-full border border-border bg-surface px-2 py-0.5 text-xs font-medium text-muted-foreground sm:inline-flex", className)}
      >
        <span className="relative flex size-2">
          {status === "live" && <span className="absolute inline-flex size-full animate-ping rounded-full bg-emerald-400 opacity-60" />}
          <span className={cn("relative inline-flex size-2 rounded-full", label.dot)} />
        </span>
        {label.text}
      </span>
    </Tooltip>
  );
}
