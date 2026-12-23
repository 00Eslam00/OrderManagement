import { useState } from "react";
import { toast } from "sonner";
import { FormField } from "@/components/shared/form-field";
import { FormError } from "@/components/shared/states";
import { Button } from "@/components/ui/button";
import { Dialog, DialogBody, DialogContent, DialogFooter } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { formatNumber } from "@/lib/format";
import { isApiError } from "@/services/api/errors";
import { useCreateStock, useRestock } from "./queries";

const MAX = 1_000_000;

/**
 * Restock (adds to on-hand; 1–1,000,000) or start tracking (initial quantity; 0–1,000,000). Inventory has no
 * "set level" or "remove stock" operation, so neither is offered.
 */
export function StockDialog({
  productId,
  productName,
  mode,
  open,
  onOpenChange,
  onHand,
}: {
  productId: string;
  productName: string;
  mode: "restock" | "track";
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onHand?: number;
}) {
  const restock = useRestock(productId);
  const create = useCreateStock(productId);
  const mutation = mode === "restock" ? restock : create;
  const min = mode === "restock" ? 1 : 0;
  // Rendered only while open, so this starts fresh each time.
  const [value, setValue] = useState(mode === "restock" ? "" : "0");
  const [error, setError] = useState<string | null>(null);

  const quantity = Number(value);

  const submit = (event: React.FormEvent) => {
    event.preventDefault();
    if (!Number.isInteger(quantity) || quantity < min || quantity > MAX) {
      setError(`Enter a whole number from ${formatNumber(min)} to ${formatNumber(MAX)}.`);
      return;
    }
    mutation.mutate(quantity, {
      onSuccess: () => {
        toast.success(mode === "restock" ? `Added ${formatNumber(quantity)} to ${productName}` : `Now tracking stock for ${productName}`);
        onOpenChange(false);
      },
      onError: (e) => {
        if (isApiError(e)) {
          const field = Object.values(e.fieldErrors)[0]?.[0];
          if (field) setError(field);
        }
      },
    });
  };

  return (
    <Dialog open={open} onOpenChange={(next) => !mutation.isPending && onOpenChange(next)}>
      <DialogContent
        size="sm"
        title={mode === "restock" ? "Restock" : "Track stock"}
        description={mode === "restock" ? `Add received goods to ${productName}.` : `Start tracking stock for ${productName} so it can be reserved for orders.`}
      >
        <form onSubmit={submit} noValidate className="contents">
          <DialogBody className="flex flex-col gap-4">
            {mutation.error && !error ? <FormError error={mutation.error} /> : null}
            <FormField
              label={mode === "restock" ? "Quantity received" : "Initial quantity on hand"}
              error={error ?? undefined}
              hint={
                mode === "restock" && onHand !== undefined && Number.isInteger(quantity) && quantity > 0
                  ? `On hand becomes ${formatNumber(onHand + quantity)}.`
                  : undefined
              }
            >
              <Input
                type="number"
                inputMode="numeric"
                min={min}
                max={MAX}
                step={1}
                autoFocus
                className="tabular"
                value={value}
                onChange={(event) => {
                  setValue(event.target.value);
                  setError(null);
                }}
              />
            </FormField>
          </DialogBody>
          <DialogFooter>
            <Button type="button" onClick={() => onOpenChange(false)} disabled={mutation.isPending}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" loading={mutation.isPending}>
              {mode === "restock" ? "Add stock" : "Start tracking"}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
