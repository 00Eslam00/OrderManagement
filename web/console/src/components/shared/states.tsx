import { AlertTriangle, Lock, RefreshCw, SearchX, WifiOff, type LucideIcon } from "lucide-react";
import type { ReactNode } from "react";
import { Button } from "@/components/ui/button";
import { describeError, isApiError } from "@/services/api/errors";
import { cn } from "@/lib/utils";

export function EmptyState({
  icon: Icon,
  title,
  description,
  action,
  className,
  compact,
}: {
  icon: LucideIcon;
  title: string;
  description?: ReactNode;
  action?: ReactNode;
  className?: string;
  compact?: boolean;
}) {
  return (
    <div className={cn("flex flex-col items-center justify-center px-6 text-center", compact ? "py-8" : "py-14", className)}>
      <div className="relative mb-4">
        <div className="absolute inset-0 -m-3 rounded-full bg-primary-soft/60 blur-md dark:bg-primary-soft/40" aria-hidden />
        <div className="relative flex size-11 items-center justify-center rounded-xl border border-border bg-surface shadow-card">
          <Icon className="size-5 text-muted-foreground" aria-hidden />
        </div>
      </div>
      <h3 className="text-sm font-semibold text-foreground">{title}</h3>
      {description && <p className="mt-1 max-w-sm text-[13px] text-muted-foreground">{description}</p>}
      {action && <div className="mt-5 flex flex-wrap justify-center gap-2">{action}</div>}
    </div>
  );
}

/** A failed load, with a retry. Messages come from describeError: no stack traces, no server internals. */
export function ErrorState({
  error,
  onRetry,
  title,
  className,
  compact,
}: {
  error: unknown;
  onRetry?: () => void;
  title?: string;
  className?: string;
  compact?: boolean;
}) {
  const api = isApiError(error) ? error : null;
  const offline = api?.kind === "network";
  const forbidden = api?.isForbidden;
  const notFound = api?.isNotFound;
  const Icon = offline ? WifiOff : forbidden ? Lock : notFound ? SearchX : AlertTriangle;
  const heading =
    title ?? (offline ? "You're offline" : forbidden ? "Access denied" : notFound ? "Not found" : "Couldn't load this");

  return (
    <div role="alert" className={cn("flex flex-col items-center justify-center px-6 text-center", compact ? "py-8" : "py-14", className)}>
      <div
        className={cn(
          "mb-4 flex size-11 items-center justify-center rounded-xl border",
          notFound || forbidden ? "border-border bg-surface-sunken text-muted-foreground" : "border-transparent bg-danger-soft text-danger-soft-foreground",
        )}
      >
        <Icon className="size-5" aria-hidden />
      </div>
      <h3 className="text-sm font-semibold text-foreground">{heading}</h3>
      <p className="mt-1 max-w-sm text-[13px] text-muted-foreground">{describeError(error)}</p>
      {api?.correlationId && (
        <p className="mt-2 font-mono text-[11px] text-subtle-foreground">Reference {api.correlationId.slice(0, 8)}</p>
      )}
      {onRetry && !notFound && !forbidden && (
        <Button className="mt-5" size="sm" onClick={onRetry}>
          <RefreshCw /> Try again
        </Button>
      )}
    </div>
  );
}

/** Inline banner for form-level errors (the field-level ones sit under each field). */
export function FormError({ error }: { error: unknown }) {
  if (!error) return null;
  return (
    <div role="alert" className="flex items-start gap-2.5 rounded-lg border border-danger/20 bg-danger-soft px-3 py-2.5 text-[13px] text-danger-soft-foreground">
      <AlertTriangle className="mt-0.5 size-4 shrink-0" aria-hidden />
      <span>{describeError(error)}</span>
    </div>
  );
}
