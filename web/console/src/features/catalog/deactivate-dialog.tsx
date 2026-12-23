import { toast } from "sonner";
import { ConfirmDialog } from "@/components/shared/confirm-dialog";
import { FormError } from "@/components/shared/states";
import type { Product } from "@/types/api";
import { useDeactivateProduct } from "./queries";

export function DeactivateProductDialog({ product, onOpenChange }: { product: Product | null; onOpenChange: (open: boolean) => void }) {
  const deactivate = useDeactivateProduct();
  return (
    <ConfirmDialog
      open={!!product}
      onOpenChange={(open) => {
        if (!open) deactivate.reset();
        onOpenChange(open);
      }}
      title={`Deactivate ${product?.name ?? "product"}?`}
      description="It disappears from the catalog and can't be ordered. Past orders keep showing it. The catalog has no way to reactivate it."
      confirmLabel="Deactivate"
      busy={deactivate.isPending}
      onConfirm={() =>
        product &&
        deactivate.mutate(product.id, {
          onSuccess: () => {
            toast.success(`${product.name} deactivated`);
            onOpenChange(false);
          },
        })
      }
    >
      {deactivate.error ? <FormError error={deactivate.error} /> : null}
    </ConfirmDialog>
  );
}
