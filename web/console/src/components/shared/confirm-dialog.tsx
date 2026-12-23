import * as AlertDialog from "@radix-ui/react-alert-dialog";
import { AlertTriangle } from "lucide-react";
import type { ReactNode } from "react";
import { Button } from "@/components/ui/button";
import { overlayClass } from "@/components/ui/dialog";
import { cn } from "@/lib/utils";

/** Confirmation for destructive actions. Focus starts on Cancel, so Enter never destroys by accident. */
export function ConfirmDialog({
  open,
  onOpenChange,
  title,
  description,
  confirmLabel,
  onConfirm,
  busy,
  children,
  destructive = true,
  confirmDisabled,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  description: ReactNode;
  confirmLabel: string;
  onConfirm: () => void;
  busy?: boolean;
  children?: ReactNode;
  destructive?: boolean;
  confirmDisabled?: boolean;
}) {
  return (
    <AlertDialog.Root open={open} onOpenChange={(next) => !busy && onOpenChange(next)}>
      <AlertDialog.Portal>
        <AlertDialog.Overlay className={overlayClass} />
        <AlertDialog.Content
          className={cn(
            "fixed top-1/2 left-1/2 z-50 w-[calc(100vw-2rem)] max-w-md -translate-x-1/2 -translate-y-1/2 rounded-xl border border-border bg-surface shadow-pop outline-none",
            "data-[state=open]:animate-in data-[state=open]:fade-in-0 data-[state=open]:zoom-in-[0.98]",
          )}
        >
          <div className="flex gap-4 px-6 pt-6 pb-4">
            {destructive && (
              <div className="flex size-10 shrink-0 items-center justify-center rounded-full bg-danger-soft text-danger-soft-foreground">
                <AlertTriangle className="size-5" aria-hidden />
              </div>
            )}
            <div className="min-w-0 flex-1">
              <AlertDialog.Title className="text-base font-semibold tracking-[-0.01em]">{title}</AlertDialog.Title>
              <AlertDialog.Description className="mt-1.5 text-[13px] text-muted-foreground">{description}</AlertDialog.Description>
              {children && <div className="mt-4">{children}</div>}
            </div>
          </div>
          <div className="flex flex-col-reverse gap-2 rounded-b-xl border-t border-border bg-surface-muted px-6 py-3.5 sm:flex-row sm:justify-end">
            <AlertDialog.Cancel asChild>
              <Button disabled={busy}>Keep it</Button>
            </AlertDialog.Cancel>
            <Button
              variant={destructive ? "danger" : "primary"}
              loading={busy}
              disabled={confirmDisabled}
              onClick={(event) => {
                event.preventDefault();
                onConfirm();
              }}
            >
              {confirmLabel}
            </Button>
          </div>
        </AlertDialog.Content>
      </AlertDialog.Portal>
    </AlertDialog.Root>
  );
}
