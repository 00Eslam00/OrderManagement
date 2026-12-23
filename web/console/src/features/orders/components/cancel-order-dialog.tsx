import { useState } from "react";
import { ConfirmDialog } from "@/components/shared/confirm-dialog";
import { FormField } from "@/components/shared/form-field";
import { FormError } from "@/components/shared/states";
import { Textarea } from "@/components/ui/input";
import { isApiError } from "@/services/api/errors";
import { shortId } from "@/lib/utils";
import { useCancelOrder } from "../queries";

const QUICK_REASONS = ["Customer request", "Ordered by mistake", "Wrong shipping address", "Duplicate order"];
const MAX = 500;

/** Cancel with a reason (required by the backend, 1–500 characters). Render it only while open, so it starts fresh. */
export function CancelOrderDialog({
  orderId,
  open,
  onOpenChange,
  status,
}: {
  orderId: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  status: string;
}) {
  const cancel = useCancelOrder(orderId);
  const [reason, setReason] = useState("");
  const [touched, setTouched] = useState(false);

  const trimmed = reason.trim();
  const fieldError = touched && !trimmed ? "A reason is required." : undefined;
  const serverFieldError = isApiError(cancel.error) ? cancel.error.fieldErrors.Reason?.[0] : undefined;

  return (
    <ConfirmDialog
      open={open}
      onOpenChange={onOpenChange}
      title={`Cancel order ${shortId(orderId)}?`}
      description={
        status === "Paid"
          ? "The payment will be refunded and reserved stock released. This can't be undone."
          : "Reserved stock will be released. This can't be undone."
      }
      confirmLabel="Cancel order"
      busy={cancel.isPending}
      onConfirm={() => {
        setTouched(true);
        if (!trimmed) return;
        cancel.mutate(trimmed, { onSuccess: () => onOpenChange(false) });
      }}
    >
      <div className="flex flex-col gap-3">
        {cancel.error && !serverFieldError ? <FormError error={cancel.error} /> : null}
        <FormField label="Reason" error={fieldError ?? serverFieldError} hint={`${trimmed.length}/${MAX} characters. Shown on the order.`}>
          <Textarea
            value={reason}
            maxLength={MAX}
            rows={3}
            autoFocus
            onChange={(event) => setReason(event.target.value)}
            onBlur={() => setTouched(true)}
            placeholder="Why is this order being cancelled?"
          />
        </FormField>
        <div className="flex flex-wrap gap-1.5" aria-label="Common reasons">
          {QUICK_REASONS.map((quick) => (
            <button
              key={quick}
              type="button"
              onClick={() => setReason(quick)}
              className="rounded-full border border-border bg-surface px-2.5 py-1 text-xs text-muted-foreground transition-colors hover:border-border-strong hover:text-foreground"
            >
              {quick}
            </button>
          ))}
        </div>
      </div>
    </ConfirmDialog>
  );
}
