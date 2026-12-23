import { ArrowRight, Boxes, CheckCircle2, CircleDollarSign, Hash, Inbox, Package, Plus, ShieldCheck, ShoppingCart, Timer, UserRound, XCircle } from "lucide-react";
import { lazy, Suspense, useState, type FormEvent } from "react";
import { Link, useNavigate } from "react-router";
import { PageContainer, PageHeader } from "@/components/shared/page-header";
import { StatCard } from "@/components/shared/stat-card";
import { EmptyState, ErrorState } from "@/components/shared/states";
import { Button } from "@/components/ui/button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { can, hasRole, isStaff } from "@/features/auth/permissions";
import { useCurrentUser } from "@/features/auth/use-session";
import { useCatalogCounts } from "@/features/catalog/queries";
import { OrdersTable } from "@/features/orders/components/orders-table";
import { useLiveOrders } from "@/features/orders/hooks/use-live-orders";
import { formatMoney, formatNumber } from "@/lib/format";
import { isGuid } from "@/lib/utils";
import { StatusBreakdown } from "./status-breakdown";
import { summarize, useOrderStats } from "./use-order-stats";

// Recharts is the heaviest dependency: load it after the KPIs have painted.
const OrdersChart = lazy(async () => ({ default: (await import("./orders-chart")).OrdersChart }));

function greeting() {
  const hour = new Date().getHours();
  return hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
}

function Lookup() {
  const navigate = useNavigate();
  const [value, setValue] = useState("");
  const [error, setError] = useState(false);
  const go = (to: (id: string) => string) => (event?: FormEvent) => {
    event?.preventDefault();
    if (!isGuid(value)) return setError(true);
    navigate(to(value.trim().toLowerCase()));
  };
  return (
    <Card>
      <CardHeader title="Find orders" icon={<Hash />} description="Open an order, or list a customer's orders, by ID." />
      <CardBody>
        <form onSubmit={go((id) => `/orders/${id}`)} className="flex flex-col gap-3">
          <Input
            value={value}
            onChange={(event) => {
              setValue(event.target.value);
              setError(false);
            }}
            placeholder="Order or customer ID"
            aria-label="Order or customer ID"
            aria-invalid={error || undefined}
            className="font-mono text-[12.5px]"
          />
          {error && <p className="-mt-1 text-xs text-danger-soft-foreground" role="alert">Enter a full ID (a GUID).</p>}
          <div className="grid grid-cols-2 gap-2">
            <Button type="submit">
              <Hash /> Open order
            </Button>
            <Button type="button" onClick={() => go((id) => `/orders?customer=${id}`)()}>
              <UserRound /> Customer
            </Button>
          </div>
        </form>
      </CardBody>
    </Card>
  );
}

function QuickActions() {
  const user = useCurrentUser();
  const counts = useCatalogCounts();
  const admin = can(user, "catalog.manage");
  const actions = [
    { to: "/orders/new", icon: ShoppingCart, label: "Place an order", show: true },
    { to: "/products", icon: Package, label: admin ? "Manage products" : "Browse products", show: true },
    { to: "/inventory", icon: Boxes, label: "Restock inventory", show: can(user, "inventory.manage") },
    { to: "/access", icon: ShieldCheck, label: "Grant roles", show: can(user, "access.manage") },
  ].filter((action) => action.show);

  return (
    <Card>
      <CardHeader
        title="Catalog & shortcuts"
        icon={<Package />}
        description={
          counts.data ? (
            <>
              <span className="font-medium text-foreground tabular">{formatNumber(counts.data.active)}</span> active products
              {admin && counts.data.inactive > 0 && <> · {formatNumber(counts.data.inactive)} inactive</>}
            </>
          ) : counts.isPending ? (
            <Skeleton className="mt-1 h-3 w-28" />
          ) : undefined
        }
      />
      <ul className="p-2">
        {actions.map((action) => (
          <li key={action.to}>
            <Link
              to={action.to}
              className="group flex items-center gap-3 rounded-lg px-3 py-2.5 text-[13px] font-medium transition-colors hover:bg-surface-sunken"
            >
              <span className="flex size-8 items-center justify-center rounded-lg border border-border bg-surface">
                <action.icon className="size-4 text-muted-foreground" aria-hidden />
              </span>
              {action.label}
              <ArrowRight className="ms-auto size-4 text-subtle-foreground transition-transform group-hover:translate-x-0.5" aria-hidden />
            </Link>
          </li>
        ))}
      </ul>
    </Card>
  );
}

export function DashboardPage() {
  const user = useCurrentUser();
  const staff = isStaff(user);
  const ownsOrders = !staff || hasRole(user, "customer");
  // Staff list their own orders by passing their own id (the API requires a customerId for staff).
  const stats = useOrderStats(staff ? user.id : undefined, ownsOrders);
  const summary = stats.data ? summarize(stats.data.orders) : null;
  const recent = stats.data?.orders.slice(0, 6);
  useLiveOrders(recent);

  const firstName = user.fullName.split(/\s+/)[0] ?? user.fullName;
  const scopeNote = stats.data?.capped ? `Based on your ${formatNumber(stats.data.orders.length)} most recent orders.` : null;

  return (
    <PageContainer>
      <PageHeader
        title={`${greeting()}, ${firstName}`}
        description={
          staff
            ? "Your orders at a glance, plus shortcuts into operations. Platform-wide totals need a reporting API the backend doesn't have yet."
            : "Here's where your orders stand."
        }
        actions={
          <>
            <Button asChild>
              <Link to="/orders">View orders</Link>
            </Button>
            <Button variant="primary" asChild>
              <Link to="/orders/new">
                <Plus /> New order
              </Link>
            </Button>
          </>
        }
      />

      {ownsOrders && (
        <section aria-labelledby="my-orders-heading" className="mb-8">
          <div className="mb-3 flex items-baseline justify-between gap-4">
            <h2 id="my-orders-heading" className="text-sm font-semibold">{staff ? "Your orders" : "Overview"}</h2>
            {scopeNote && <p className="text-xs text-muted-foreground">{scopeNote}</p>}
          </div>

          {stats.error ? (
            <Card>
              <ErrorState error={stats.error} onRetry={() => void stats.refetch()} />
            </Card>
          ) : (
            <>
              <div className="grid grid-cols-2 gap-4 lg:grid-cols-4">
                <StatCard label="Total orders" icon={Inbox} loading={stats.isPending} value={formatNumber(stats.data?.totalCount ?? 0)} hint="All time" />
                <StatCard
                  label="In progress"
                  icon={Timer}
                  loading={stats.isPending}
                  value={formatNumber(summary?.open ?? 0)}
                  hint="Pending, reserved, paid or shipped"
                />
                <StatCard label="Delivered" icon={CheckCircle2} loading={stats.isPending} value={formatNumber(summary?.delivered ?? 0)} hint="Completed orders" />
                <StatCard
                  label="Order value"
                  icon={CircleDollarSign}
                  loading={stats.isPending}
                  value={summary?.primaryCurrency ? formatMoney(summary.value, summary.primaryCurrency) : "—"}
                  hint={
                    summary?.otherCurrencies.length
                      ? `${summary.primaryCurrency} only · also ${summary.otherCurrencies.join(", ")}`
                      : "Excludes failed and cancelled"
                  }
                />
              </div>

              {stats.data && stats.data.totalCount === 0 ? (
                <Card className="mt-6">
                  <EmptyState
                    icon={ShoppingCart}
                    title="No orders yet"
                    description="Place your first order and follow it live: stock reservation, payment, shipping and delivery."
                    action={
                      <Button variant="primary" asChild>
                        <Link to="/orders/new">
                          <Plus /> Place an order
                        </Link>
                      </Button>
                    }
                  />
                </Card>
              ) : (
                <>
                  <div className="mt-6 grid gap-6 lg:grid-cols-[minmax(0,1fr)_380px]">
                    {stats.data && summary ? (
                      <Suspense fallback={<Skeleton className="h-[372px] rounded-xl" />}>
                        <OrdersChart orders={stats.data.orders} currency={summary.primaryCurrency} multiCurrency={summary.otherCurrencies.length > 0} />
                      </Suspense>
                    ) : (
                      <Skeleton className="h-[372px] rounded-xl" />
                    )}
                    {stats.data && summary ? (
                      <StatusBreakdown byStatus={summary.byStatus} total={stats.data.orders.length} />
                    ) : (
                      <Skeleton className="h-[372px] rounded-xl" />
                    )}
                  </div>
                  {summary && summary.unsuccessful > 0 && (
                    <p className="mt-3 flex items-center gap-1.5 text-xs text-muted-foreground">
                      <XCircle className="size-3.5" aria-hidden /> {formatNumber(summary.unsuccessful)} order{summary.unsuccessful === 1 ? "" : "s"} failed or
                      {" "}were cancelled.
                    </p>
                  )}

                  <Card className="mt-6">
                    <CardHeader
                      title="Recent orders"
                      description="Statuses update live."
                      actions={
                        <Button variant="ghost" size="sm" asChild>
                          <Link to="/orders">
                            View all <ArrowRight />
                          </Link>
                        </Button>
                      }
                    />
                    <OrdersTable orders={recent} loading={stats.isPending} compact />
                  </Card>
                </>
              )}
            </>
          )}
        </section>
      )}

      {staff && (
        <section aria-labelledby="ops-heading">
          <h2 id="ops-heading" className="mb-3 text-sm font-semibold">Operations</h2>
          <div className="grid gap-6 md:grid-cols-2">
            <Lookup />
            <QuickActions />
          </div>
        </section>
      )}

    </PageContainer>
  );
}
