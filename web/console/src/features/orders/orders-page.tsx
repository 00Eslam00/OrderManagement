import { Hash, Inbox, Plus, SearchX, UserRound } from "lucide-react";
import { useState, type FormEvent } from "react";
import { Link, useNavigate, useSearchParams } from "react-router";
import { PageContainer, PageHeader } from "@/components/shared/page-header";
import { Pagination } from "@/components/shared/pagination";
import { EmptyState } from "@/components/shared/states";
import { IdText } from "@/components/shared/copy-button";
import { Button } from "@/components/ui/button";
import { Card } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Segmented } from "@/components/ui/segmented";
import { hasRole, isStaff } from "@/features/auth/permissions";
import { useCurrentUser } from "@/features/auth/use-session";
import { isGuid } from "@/lib/utils";
import { OrdersTable } from "./components/orders-table";
import { useLiveOrders } from "./hooks/use-live-orders";
import { useOrders } from "./queries";

const PAGE_SIZES = [10, 20, 50, 100];

function clampInt(raw: string | null, fallback: number, min: number, max: number) {
  const value = Number(raw);
  return Number.isInteger(value) && value >= min && value <= max ? value : fallback;
}

/** Jump straight to an order by its id (the backend has no order search). */
function OrderLookup({ className }: { className?: string }) {
  const navigate = useNavigate();
  const [value, setValue] = useState("");
  const [error, setError] = useState(false);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!isGuid(value)) return setError(true);
    navigate(`/orders/${value.trim().toLowerCase()}`);
  };
  return (
    <form onSubmit={submit} className={className} role="search" aria-label="Find order by ID">
      <div className="relative">
        <Hash className="pointer-events-none absolute start-3 top-1/2 size-4 -translate-y-1/2 text-subtle-foreground" aria-hidden />
        <Input
          value={value}
          onChange={(event) => {
            setValue(event.target.value);
            setError(false);
          }}
          placeholder="Go to order ID…"
          aria-label="Order ID"
          aria-invalid={error || undefined}
          className="w-full ps-9 font-mono text-[12.5px] sm:w-80"
        />
      </div>
      {error && <p className="mt-1 text-xs text-danger-soft-foreground" role="alert">Enter a full order ID (a GUID).</p>}
    </form>
  );
}

export function OrdersPage() {
  const user = useCurrentUser();
  const staff = isStaff(user);
  const [params, setParams] = useSearchParams();

  const page = clampInt(params.get("page"), 1, 1, 100_000);
  const pageSize = clampInt(params.get("size"), 20, 1, 100);
  const customerParam = params.get("customer")?.toLowerCase() ?? "";
  const customerValid = isGuid(customerParam);

  // Staff must name the customer (GET /orders requires customerId for them). Their own orders are the default
  // when they also hold the customer role.
  const scope: "mine" | "customer" = staff && customerParam ? "customer" : "mine";
  const customerId = staff ? (scope === "customer" ? (customerValid ? customerParam : undefined) : user.id) : undefined;
  const canListOwn = !staff || hasRole(user, "customer");
  const enabled = staff ? (scope === "customer" ? customerValid : canListOwn) : true;

  const orders = useOrders({ customerId, page, pageSize }, enabled);
  useLiveOrders(orders.data?.items);

  const [customerDraft, setCustomerDraft] = useState(customerParam);
  const [customerError, setCustomerError] = useState(false);

  const update = (next: Record<string, string | number | null>) => {
    const merged = new URLSearchParams(params);
    for (const [key, value] of Object.entries(next)) {
      if (value === null || value === "") merged.delete(key);
      else merged.set(key, String(value));
    }
    if (merged.get("page") === "1") merged.delete("page");
    if (merged.get("size") === "20") merged.delete("size");
    setParams(merged, { replace: false });
  };

  const staffControls = (
          <div className="flex w-full flex-col gap-3 lg:flex-row lg:items-start lg:justify-between">
            <div className="flex flex-col gap-3 sm:flex-row sm:items-start">
              <Segmented
                label="Whose orders"
                value={scope}
                onChange={(value) => {
                  if (value === "mine") {
                    setCustomerDraft("");
                    update({ customer: null, page: null });
                  } else {
                    update({ customer: customerDraft || " ", page: null });
                  }
                }}
                options={[
                  { value: "mine", label: "My orders" },
                  { value: "customer", label: "By customer" },
                ]}
              />
              {scope === "customer" && (
                <form
                  role="search"
                  aria-label="Customer orders"
                  onSubmit={(event) => {
                    event.preventDefault();
                    if (!isGuid(customerDraft)) return setCustomerError(true);
                    update({ customer: customerDraft.trim().toLowerCase(), page: null });
                  }}
                  className="flex flex-col gap-1"
                >
                  <div className="flex gap-2">
                    <div className="relative">
                      <UserRound className="pointer-events-none absolute start-3 top-1/2 size-4 -translate-y-1/2 text-subtle-foreground" aria-hidden />
                      <Input
                        value={customerDraft.trim()}
                        onChange={(event) => {
                          setCustomerDraft(event.target.value);
                          setCustomerError(false);
                        }}
                        placeholder="Customer ID"
                        aria-label="Customer ID"
                        aria-invalid={customerError || undefined}
                        className="w-full ps-9 font-mono text-[12.5px] sm:w-80"
                      />
                    </div>
                    <Button type="submit">Show orders</Button>
                  </div>
                  {customerError && <p className="text-xs text-danger-soft-foreground" role="alert">Enter a full customer ID (a GUID).</p>}
                </form>
              )}
            </div>
            <OrderLookup />
          </div>
  );

  const viewingOther = scope === "customer" && customerValid && customerParam !== user.id.toLowerCase();

  return (
    <PageContainer>
      <PageHeader
        title="Orders"
        description={
          staff
            ? "Look up any customer's orders, follow fulfillment live, and cancel orders that haven't shipped."
            : "Every order you've placed, newest first. Statuses update live as your orders move through fulfillment."
        }
        actions={
          <Button variant="primary" asChild>
            <Link to="/orders/new">
              <Plus /> New order
            </Link>
          </Button>
        }
      />

      <Card>
        {staff && !enabled && <div className="border-b border-border px-5 py-3.5">{staffControls}</div>}

        {viewingOther && (
          <div className="flex items-center gap-2 border-b border-border bg-surface-muted px-5 py-2.5 text-[13px] text-muted-foreground">
            <UserRound className="size-4" aria-hidden /> Orders from customer <IdText id={customerParam} full />
          </div>
        )}

        {!enabled ? (
          <EmptyState
            icon={UserRound}
            title={scope === "customer" ? "Choose a customer" : "Look up orders"}
            description="Enter a customer ID to see their orders, or go straight to an order by its ID. Customer IDs are shown on every order's page."
          />
        ) : (
          <OrdersTable
            orders={orders.data?.items}
            loading={orders.isPending}
            error={orders.error}
            onRetry={() => void orders.refetch()}
            empty={
              page > 1 ? (
                <EmptyState
                  icon={SearchX}
                  title="Nothing on this page"
                  description="This page is past the last order."
                  action={<Button onClick={() => update({ page: null })}>Go to the first page</Button>}
                />
              ) : (
                <EmptyState
                  icon={Inbox}
                  title={viewingOther ? "This customer has no orders" : "No orders yet"}
                  description={viewingOther ? "Orders they place will appear here." : "Pick products from the catalog and place your first order. It'll show up here and update live."}
                  action={
                    !viewingOther && (
                      <Button variant="primary" asChild>
                        <Link to="/orders/new">
                          <Plus /> Place an order
                        </Link>
                      </Button>
                    )
                  }
                />
              )
            }
            footer={
              orders.data && orders.data.totalCount > 0 ? (
                <Pagination
                  page={page}
                  pageSize={pageSize}
                  totalCount={orders.data.totalCount}
                  totalPages={orders.data.totalPages}
                  onPageChange={(next) => update({ page: next })}
                  onPageSizeChange={(size) => update({ size, page: null })}
                  pageSizes={PAGE_SIZES}
                  noun="orders"
                  busy={orders.isFetching}
                />
              ) : null
            }
            toolbar={staff ? staffControls : <p className="text-[13px] text-muted-foreground">Newest first</p>}
          />
        )}
      </Card>
    </PageContainer>
  );
}
