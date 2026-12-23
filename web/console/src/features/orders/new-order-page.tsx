import { zodResolver } from "@hookform/resolvers/zod";
import { ArrowLeft, Minus, Package, PackageSearch, Plus, ShoppingCart, Trash2 } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { useFieldArray, useForm, useWatch } from "react-hook-form";
import { Link, useNavigate, useSearchParams } from "react-router";
import { toast } from "sonner";
import { z } from "zod";
import { FormField } from "@/components/shared/form-field";
import { PageContainer, PageHeader } from "@/components/shared/page-header";
import { SearchInput } from "@/components/shared/search-input";
import { EmptyState, ErrorState, FormError } from "@/components/shared/states";
import { Button } from "@/components/ui/button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { Tooltip } from "@/components/ui/tooltip";
import { useCurrentUser } from "@/features/auth/use-session";
import { useProduct, useProducts } from "@/features/catalog/queries";
import { formatMoney, formatNumber } from "@/lib/format";
import { useLocalStorage } from "@/lib/use-local-storage";
import { cn, newIdempotencyKey } from "@/lib/utils";
import { isApiError, toFieldPath } from "@/services/api/errors";
import type { Product, ShippingAddress } from "@/types/api";
import { usePlaceOrder } from "./queries";

// Ordering's PlaceOrderValidator and Order.Place rules, checked here first so most mistakes never leave the browser.
const MAX_LINES = 50;
const MAX_QUANTITY = 1000;

const schema = z
  .object({
    shippingAddress: z.object({
      street: z.string().trim().min(1, "Street is required.").max(200, "At most 200 characters."),
      city: z.string().trim().min(1, "City is required.").max(100, "At most 100 characters."),
      postalCode: z.string().trim().min(1, "Postal code is required.").max(20, "At most 20 characters."),
      country: z.string().trim().min(1, "Country is required.").max(60, "At most 60 characters."),
    }),
    lines: z
      .array(
        z.object({
          productId: z.string(),
          productName: z.string(),
          sku: z.string(),
          unitPrice: z.number().min(0),
          currency: z.string().length(3),
          quantity: z
            .number({ error: "Enter a quantity." })
            .int("Whole units only.")
            .min(1, "At least 1.")
            .max(MAX_QUANTITY, `At most ${MAX_QUANTITY}.`),
        }),
      )
      .min(1, "Add at least one product.")
      .max(MAX_LINES, `An order can have at most ${MAX_LINES} lines.`),
  })
  .refine((value) => new Set(value.lines.map((l) => l.currency)).size <= 1, {
    path: ["lines"],
    message: "All products in an order must use the same currency.",
  });

type Values = z.infer<typeof schema>;
type Line = Values["lines"][number];

const EMPTY_ADDRESS: ShippingAddress = { street: "", city: "", postalCode: "", country: "" };

function ProductPicker({
  lines,
  currency,
  onAdd,
  full,
}: {
  lines: Line[];
  currency: string | null;
  onAdd: (product: Product) => void;
  full: boolean;
}) {
  const [search, setSearch] = useState("");
  const [page, setPage] = useState(1);
  const products = useProducts({ search, page, pageSize: 8 });
  const inCart = new Set(lines.map((l) => l.productId));

  return (
    <Card>
      <CardHeader title="Add products" icon={<PackageSearch />} description="Search the catalog by name or exact SKU." />
      <CardBody className="pb-3">
        <SearchInput value={search} onChange={(value) => { setSearch(value); setPage(1); }} placeholder="Search products…" label="Search products" maxLength={100} />
      </CardBody>
      {products.isPending ? (
        <div className="grid gap-px border-t border-border">
          {Array.from({ length: 4 }, (_, i) => (
            <div key={i} className="flex items-center gap-3 px-5 py-3">
              <Skeleton className="size-9 rounded-lg" />
              <div className="flex-1">
                <Skeleton className="h-3.5 w-40" />
                <Skeleton className="mt-1.5 h-3 w-24" />
              </div>
            </div>
          ))}
        </div>
      ) : products.error ? (
        <ErrorState error={products.error} onRetry={() => void products.refetch()} compact />
      ) : products.data.items.length === 0 ? (
        <EmptyState icon={PackageSearch} compact title={search ? "No matching products" : "The catalog is empty"} description={search ? "Try another name, or an exact SKU." : "An administrator needs to add products first."} />
      ) : (
        <>
          <ul className="border-t border-border" aria-label="Products">
            {products.data.items.map((product) => {
              const added = inCart.has(product.id);
              const otherCurrency = currency !== null && product.currency !== currency;
              const reason = added ? "Already in this order" : otherCurrency ? `This order is in ${currency}` : full ? `At most ${MAX_LINES} lines` : null;
              return (
                <li key={product.id} className="flex items-center gap-3 border-b border-border px-5 py-2.5 last:border-0">
                  <span className="flex size-9 shrink-0 items-center justify-center rounded-lg border border-border bg-surface-muted">
                    <Package className="size-4 text-muted-foreground" aria-hidden />
                  </span>
                  <div className="min-w-0 flex-1">
                    <p className="truncate text-[13px] font-medium">{product.name}</p>
                    <p className="truncate font-mono text-[11.5px] text-muted-foreground">{product.sku}</p>
                  </div>
                  <span className="text-[13px] font-medium tabular">{formatMoney(product.price, product.currency)}</span>
                  <Tooltip content={reason}>
                    <span>
                      <Button size="sm" disabled={!!reason} onClick={() => onAdd(product)} aria-label={`Add ${product.name}`}>
                        <Plus /> {added ? "Added" : "Add"}
                      </Button>
                    </span>
                  </Tooltip>
                </li>
              );
            })}
          </ul>
          {products.data.totalPages > 1 && (
            <div className="flex items-center justify-between border-t border-border px-5 py-2.5 text-[13px] text-muted-foreground">
              <span className="tabular">
                Page {page} of {products.data.totalPages}
              </span>
              <div className="flex gap-2">
                <Button size="sm" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button>
                <Button size="sm" disabled={!products.data.hasNextPage} onClick={() => setPage(page + 1)}>Next</Button>
              </div>
            </div>
          )}
        </>
      )}
    </Card>
  );
}

export function NewOrderPage() {
  const navigate = useNavigate();
  const [params] = useSearchParams();
  const user = useCurrentUser();
  // Per user: on a shared computer, one account's address must never prefill another's order.
  const [savedAddress, saveAddress] = useLocalStorage<ShippingAddress>(`oms.lastShippingAddress.${user.id}`, EMPTY_ADDRESS);
  const place = usePlaceOrder();
  const [formError, setFormError] = useState<unknown>(null);
  // One key per distinct payload: a retry of the same order is deduplicated by the server, while an edited order
  // gets a fresh key (reusing a key with a different body is a 409).
  const attempt = useRef<{ key: string; body: string } | null>(null);

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: { shippingAddress: savedAddress, lines: [] },
  });
  const { fields, append, remove } = useFieldArray({ control: form.control, name: "lines" });
  const lines = useWatch({ control: form.control, name: "lines" }) ?? [];
  const currency = lines[0]?.currency ?? null;
  const total = lines.reduce((sum, line) => sum + line.unitPrice * (Number.isFinite(line.quantity) ? line.quantity : 0), 0);
  const units = lines.reduce((sum, line) => sum + (Number.isFinite(line.quantity) ? line.quantity : 0), 0);

  const addProduct = (product: Product) => {
    if (lines.some((l) => l.productId === product.id) || lines.length >= MAX_LINES) return;
    if (currency && product.currency !== currency) return;
    append({ productId: product.id, productName: product.name, sku: product.sku, unitPrice: product.price, currency: product.currency, quantity: 1 });
    form.clearErrors("lines");
  };

  // Deep link from the catalog: /orders/new?product=<id>
  const preselect = params.get("product");
  const preselected = useProduct(preselect ?? "", !!preselect);
  const preselectDone = useRef(false);
  useEffect(() => {
    if (preselected.data && !preselectDone.current) {
      preselectDone.current = true;
      if (preselected.data.isActive) addProduct(preselected.data);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [preselected.data]);

  const submit = async (values: Values) => {
    setFormError(null);
    const order = {
      shippingAddress: values.shippingAddress,
      lines: values.lines.map(({ productId, productName, unitPrice, currency: lineCurrency, quantity }) => ({
        productId,
        productName,
        unitPrice,
        currency: lineCurrency,
        quantity,
      })),
    };
    const body = JSON.stringify(order);
    if (attempt.current?.body !== body) attempt.current = { key: newIdempotencyKey(), body };

    try {
      const { id } = await place.mutateAsync({ order, idempotencyKey: attempt.current.key });
      saveAddress(values.shippingAddress);
      attempt.current = null;
      toast.success("Order placed", { description: "Follow it live as stock is reserved, payment authorized and it ships." });
      navigate(`/orders/${id}`, { replace: true });
    } catch (error) {
      if (isApiError(error) && Object.keys(error.fieldErrors).length > 0) {
        let mapped = false;
        for (const [path, messages] of Object.entries(error.fieldErrors)) {
          const field = toFieldPath(path);
          if (field.startsWith("shippingAddress.") || field.startsWith("lines")) {
            form.setError(field as keyof Values, { message: messages.join(" ") });
            mapped = true;
          }
        }
        if (!mapped) setFormError(error);
      } else {
        setFormError(error);
      }
    }
  };

  const linesError = form.formState.errors.lines?.message ?? form.formState.errors.lines?.root?.message;
  const addressErrors = form.formState.errors.shippingAddress;

  return (
    <PageContainer width="wide">
      <Link to="/orders" className="inline-flex items-center gap-1.5 text-[13px] text-muted-foreground transition-colors hover:text-foreground">
        <ArrowLeft className="size-3.5" aria-hidden /> Orders
      </Link>
      <PageHeader
        className="mt-3"
        title="New order"
        description="Pick products, set quantities and the delivery address. Prices are captured from the catalog when you place the order."
      />

      <form onSubmit={(event) => void form.handleSubmit(submit)(event)} noValidate className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_360px]">
        <div className="flex min-w-0 flex-col gap-6">
          <div className="grid items-start gap-6 2xl:grid-cols-2">

            <Card>
              <CardHeader
                title="Order items"
                icon={<ShoppingCart />}
                description={lines.length ? `${lines.length} of ${MAX_LINES} lines · ${currency}` : `Up to ${MAX_LINES} products, one currency`}
              />
              {fields.length === 0 ? (
                <EmptyState icon={ShoppingCart} compact title="No items yet" description="Add products from the catalog to start this order." />
              ) : (
                <ul aria-label="Order items">
                  {fields.map((field, index) => {
                    const line = lines[index];
                    const error = form.formState.errors.lines?.[index]?.quantity?.message;
                    const quantity = line?.quantity ?? 1;
                    return (
                      <li key={field.id} className="border-b border-border px-5 py-3 last:border-0">
                        <div className="flex items-center gap-3">
                          <div className="min-w-0 flex-1">
                            <p className="line-clamp-2 text-[13px] font-medium">{field.productName}</p>
                            <p className="text-xs text-muted-foreground tabular">
                              {formatMoney(field.unitPrice, field.currency)} each
                            </p>
                          </div>
                          <div className="flex items-center rounded-md border border-input bg-surface shadow-xs">
                            <button
                              type="button"
                              aria-label={`Decrease quantity of ${field.productName}`}
                              className="flex size-8 items-center justify-center text-muted-foreground hover:text-foreground disabled:opacity-40"
                              disabled={quantity <= 1}
                              onClick={() => form.setValue(`lines.${index}.quantity`, Math.max(1, quantity - 1), { shouldValidate: true })}
                            >
                              <Minus className="size-3.5" />
                            </button>
                            <input
                              type="number"
                              inputMode="numeric"
                              min={1}
                              max={MAX_QUANTITY}
                              aria-label={`Quantity of ${field.productName}`}
                              aria-invalid={error ? true : undefined}
                              className="h-8 w-12 border-x border-input bg-transparent text-center text-[13px] tabular outline-none [appearance:textfield] focus-visible:bg-primary-soft/40 [&::-webkit-inner-spin-button]:appearance-none"
                              {...form.register(`lines.${index}.quantity`, { valueAsNumber: true })}
                            />
                            <button
                              type="button"
                              aria-label={`Increase quantity of ${field.productName}`}
                              className="flex size-8 items-center justify-center text-muted-foreground hover:text-foreground disabled:opacity-40"
                              disabled={quantity >= MAX_QUANTITY}
                              onClick={() => form.setValue(`lines.${index}.quantity`, Math.min(MAX_QUANTITY, (Number.isFinite(quantity) ? quantity : 0) + 1), { shouldValidate: true })}
                            >
                              <Plus className="size-3.5" />
                            </button>
                          </div>
                          <span className="w-24 text-end text-[13px] font-medium tabular">
                            {formatMoney(field.unitPrice * (Number.isFinite(quantity) ? quantity : 0), field.currency)}
                          </span>
                          <Button type="button" variant="ghost" size="icon-sm" aria-label={`Remove ${field.productName}`} onClick={() => remove(index)}>
                            <Trash2 />
                          </Button>
                        </div>
                        {error && <p className="mt-1.5 text-xs text-danger-soft-foreground" role="alert">{error}</p>}
                      </li>
                    );
                  })}
                </ul>
              )}
              {linesError && (
                <p className="border-t border-border px-5 py-2.5 text-xs text-danger-soft-foreground" role="alert">
                  {linesError}
                </p>
              )}
            </Card>
            <ProductPicker lines={lines} currency={currency} onAdd={addProduct} full={lines.length >= MAX_LINES} />
          </div>

          <Card>
            <CardHeader title="Shipping address" description="Where the courier delivers the parcel." />
            <CardBody className="grid gap-4 sm:grid-cols-2">
              <FormField label="Street" className="sm:col-span-2" error={addressErrors?.street?.message}>
                <Input autoComplete="street-address" {...form.register("shippingAddress.street")} />
              </FormField>
              <FormField label="City" error={addressErrors?.city?.message}>
                <Input autoComplete="address-level2" {...form.register("shippingAddress.city")} />
              </FormField>
              <FormField label="Postal code" error={addressErrors?.postalCode?.message}>
                <Input autoComplete="postal-code" {...form.register("shippingAddress.postalCode")} />
              </FormField>
              <FormField label="Country" className="sm:col-span-2" error={addressErrors?.country?.message}>
                <Input autoComplete="country-name" {...form.register("shippingAddress.country")} />
              </FormField>
            </CardBody>
          </Card>
        </div>

        <aside className="xl:sticky xl:top-20 xl:self-start">
          <Card>
            <CardHeader title="Summary" />
            <CardBody className="flex flex-col gap-3">
              <div className="flex justify-between text-[13px]">
                <span className="text-muted-foreground">Products</span>
                <span className="tabular">{formatNumber(lines.length)}</span>
              </div>
              <div className="flex justify-between text-[13px]">
                <span className="text-muted-foreground">Units</span>
                <span className="tabular">{formatNumber(units)}</span>
              </div>
              <div className="flex items-baseline justify-between border-t border-border pt-3">
                <span className="text-[13px] font-medium">Total</span>
                <span className={cn("text-xl font-semibold tracking-[-0.01em] tabular", !currency && "text-subtle-foreground")}>
                  {currency ? formatMoney(total, currency) : "—"}
                </span>
              </div>
              <FormError error={formError} />
              <Button type="submit" variant="primary" size="lg" className="mt-1 w-full" loading={place.isPending} disabled={lines.length === 0}>
                Place order
              </Button>
              <p className="text-xs leading-relaxed text-muted-foreground">
                Stock is reserved and payment authorized automatically after you place the order. You can cancel it until it ships.
              </p>
            </CardBody>
          </Card>
        </aside>
      </form>
    </PageContainer>
  );
}
