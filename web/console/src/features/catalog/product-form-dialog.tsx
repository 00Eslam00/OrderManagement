import { zodResolver } from "@hookform/resolvers/zod";
import { useEffect } from "react";
import { useForm } from "react-hook-form";
import { toast } from "sonner";
import { z } from "zod";
import { FormField } from "@/components/shared/form-field";
import { FormError } from "@/components/shared/states";
import { Button } from "@/components/ui/button";
import { Dialog, DialogBody, DialogContent, DialogFooter } from "@/components/ui/dialog";
import { Input, Textarea } from "@/components/ui/input";
import { isApiError, toFieldPath } from "@/services/api/errors";
import type { Product } from "@/types/api";
import { useCreateProduct, useUpdateProduct } from "./queries";

// Catalog's CreateProductValidator / UpdateProductValidator and Product.Create rules.
const schema = z.object({
  sku: z
    .string()
    .trim()
    .toUpperCase()
    .regex(/^[A-Z0-9][A-Z0-9-]{2,31}$/, "3–32 letters, digits or '-', starting with a letter or digit."),
  name: z.string().trim().min(1, "Name is required.").max(200, "At most 200 characters."),
  description: z.string().max(2000, "At most 2000 characters."),
  price: z.number({ error: "Enter a price." }).min(0, "Price can't be negative.").max(999_999_999, "That price is too large."),
  currency: z
    .string()
    .trim()
    .toUpperCase()
    .regex(/^[A-Z]{3}$/, "A three-letter ISO 4217 code, like USD."),
});

type Values = z.infer<typeof schema>;

export function ProductFormDialog({
  open,
  onOpenChange,
  product,
  onCreated,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** Edit this product; omit to create one. */
  product?: Product;
  onCreated?: (id: string) => void;
}) {
  const editing = !!product;
  const create = useCreateProduct();
  const update = useUpdateProduct(product?.id ?? "");
  const mutation = editing ? update : create;

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: { sku: "", name: "", description: "", price: 0, currency: "USD" },
  });

  useEffect(() => {
    if (!open) return;
    mutation.reset();
    form.reset(
      product
        ? { sku: product.sku, name: product.name, description: product.description ?? "", price: product.price, currency: product.currency }
        : { sku: "", name: "", description: "", price: 0, currency: "USD" },
    );
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, product]);

  const onSubmit = form.handleSubmit(async (values) => {
    const body = { name: values.name, description: values.description.trim() || null, price: values.price, currency: values.currency };
    try {
      if (editing) {
        await update.mutateAsync(body);
        toast.success("Product updated");
      } else {
        const { id } = await create.mutateAsync({ ...body, sku: values.sku });
        toast.success("Product created", { description: "Track its stock in Inventory so it can be ordered." });
        onCreated?.(id);
      }
      onOpenChange(false);
    } catch (error) {
      if (isApiError(error)) {
        if (error.code === "Product.DuplicateSku") return form.setError("sku", { message: error.message });
        for (const [path, messages] of Object.entries(error.fieldErrors)) {
          const field = toFieldPath(path) as keyof Values;
          if (field in values) form.setError(field, { message: messages.join(" ") });
        }
      }
    }
  });

  const errors = form.formState.errors;
  const fieldErrorCount = isApiError(mutation.error) ? Object.keys(mutation.error.fieldErrors).length : 0;

  return (
    <Dialog open={open} onOpenChange={(next) => !mutation.isPending && onOpenChange(next)}>
      <DialogContent
        title={editing ? "Edit product" : "New product"}
        description={editing ? "Price changes apply to new orders only; placed orders keep their price." : "Add a product to the catalog. Its SKU can't change later."}
      >
        <form onSubmit={onSubmit} noValidate className="contents">
          <DialogBody className="grid gap-4 sm:grid-cols-2">
            {mutation.error && fieldErrorCount === 0 && !(isApiError(mutation.error) && mutation.error.code === "Product.DuplicateSku") && (
              <div className="sm:col-span-2">
                <FormError error={mutation.error} />
              </div>
            )}
            <FormField label="SKU" error={errors.sku?.message} hint={editing ? "Fixed once created." : "Stored in upper case."}>
              <Input className="font-mono uppercase" disabled={editing} autoFocus={!editing} {...form.register("sku")} />
            </FormField>
            <FormField label="Name" error={errors.name?.message}>
              <Input autoFocus={editing} {...form.register("name")} />
            </FormField>
            <FormField label="Price" error={errors.price?.message}>
              <Input type="number" inputMode="decimal" step="0.01" min={0} className="tabular" {...form.register("price", { valueAsNumber: true })} />
            </FormField>
            <FormField label="Currency" error={errors.currency?.message}>
              <Input className="uppercase" maxLength={3} {...form.register("currency")} />
            </FormField>
            <FormField label="Description" optional className="sm:col-span-2" error={errors.description?.message}>
              <Textarea rows={3} maxLength={2000} {...form.register("description")} />
            </FormField>
          </DialogBody>
          <DialogFooter>
            <Button type="button" onClick={() => onOpenChange(false)} disabled={mutation.isPending}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" loading={mutation.isPending}>
              {editing ? "Save changes" : "Create product"}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
