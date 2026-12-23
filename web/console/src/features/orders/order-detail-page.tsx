import { AlertTriangle, ArrowLeft, Ban, History, MapPin, Package, RefreshCw, ShieldCheck, UserRound } from "lucide-react";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { IdText } from "@/components/shared/copy-button";
import { PageContainer } from "@/components/shared/page-header";
import { EmptyState, ErrorState } from "@/components/shared/states";
import { Button } from "@/components/ui/button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { Tooltip } from "@/components/ui/tooltip";
import { can, isStaff } from "@/features/auth/permissions";
import { useCurrentUser } from "@/features/auth/use-session";
import { formatDateTime, formatMoney, formatNumber, formatRelative } from "@/lib/format";
import { isGuid, shortId } from "@/lib/utils";
import type { OrderDetails } from "@/types/api";
import { CancelOrderDialog } from "./components/cancel-order-dialog";
import { PaymentCard, ShipmentCard } from "./components/fulfillment-cards";
import { OrderProgress } from "./components/order-progress";
import { OrderTimeline } from "./components/order-timeline";
import { OrderStatusBadge } from "./components/status-badge";
import { useHubStatus } from "./hooks/use-hub-status";
import { useOrderTracking } from "./hooks/use-order-tracking";
import { canCancel, isInProgress, orderStatusMeta } from "./lib/order-status";
import { useOrder, usePayment, useShipment } from "./queries";

function DetailSkeleton() {
  return (
    <PageContainer>
      <Skeleton className="h-4 w-20" />
      <Skeleton className="mt-4 h-7 w-64" />
      <Skeleton className="mt-2 h-4 w-80" />
      <Skeleton className="mt-6 h-24 w-full rounded-xl" />
      <div className="mt-6 grid gap-6 lg:grid-cols-3">
        <Skeleton className="h-72 rounded-xl lg:col-span-2" />
        <Skeleton className="h-72 rounded-xl" />
      </div>
    </PageContainer>
  );
}

function LineItems({ order }: { order: OrderDetails }) {
  const units = order.lines.reduce((sum, line) => sum + line.quantity, 0);
  return (
    <Card>
      <CardHeader
        title="Items"
        icon={<Package />}
        description={`${formatNumber(order.lines.length)} product${order.lines.length === 1 ? "" : "s"} · ${formatNumber(units)} unit${units === 1 ? "" : "s"}`}
      />
      <Table>
        <caption className="sr-only">Order lines</caption>
        <THead>
          <TR>
            <TH scope="col">Product</TH>
            <TH scope="col" className="text-end">Unit price</TH>
            <TH scope="col" className="text-end">Qty</TH>
            <TH scope="col" className="text-end">Line total</TH>
          </TR>
        </THead>
        <TBody>
          {order.lines.map((line) => (
            <TR key={line.productId}>
              <TD>
                <Link to={`/products/${line.productId}`} className="font-medium text-foreground hover:text-primary hover:underline">
                  {line.productName}
                </Link>
              </TD>
              <TD className="text-end tabular text-muted-foreground">{formatMoney(line.unitPrice, order.currency)}</TD>
              <TD className="text-end tabular">{formatNumber(line.quantity)}</TD>
              <TD className="text-end font-medium tabular">{formatMoney(line.lineTotal, order.currency)}</TD>
            </TR>
          ))}
        </TBody>
      </Table>
      {/* The order carries only a total: no tax, discount or shipping fields exist in the backend model. */}
      <div className="flex items-center justify-between border-t border-border bg-surface-muted px-5 py-3.5 rounded-b-xl">
        <span className="text-[13px] font-medium text-muted-foreground">Order total</span>
        <span className="text-base font-semibold tabular">{formatMoney(order.totalAmount, order.currency)}</span>
      </div>
    </Card>
  );
}

export function OrderDetailPage() {
  const { id = "" } = useParams();
  const valid = isGuid(id);
  const user = useCurrentUser();
  const hub = useHubStatus();
  const [cancelOpen, setCancelOpen] = useState(false);

  // Live pushes keep this current; without the hub, unfinished orders poll instead.
  const pollWhenOffline = (order?: OrderDetails) => (order && isInProgress(order.status) && hub !== "live" ? 10_000 : false);
  const order = useOrder(id, { refetchInterval: (query) => (valid ? pollWhenOffline(query.state.data) : false) });
  const loaded = !!order.data;
  const payment = usePayment(id, loaded);
  const shipment = useShipment(id, loaded);
  const { tracking } = useOrderTracking(id, loaded);

  if (!valid) {
    return (
      <PageContainer>
        <EmptyState icon={AlertTriangle} title="That isn't an order ID" description="Order IDs are GUIDs, like the ones in the orders list." action={<Button asChild><Link to="/orders">Back to orders</Link></Button>} />
      </PageContainer>
    );
  }

  if (order.isPending) return <DetailSkeleton />;

  if (order.error || !order.data) {
    return (
      <PageContainer>
        <Card>
          <ErrorState
            error={order.error}
            title="Order not found"
            onRetry={() => void order.refetch()}
          />
          <div className="-mt-8 flex justify-center pb-10">
            <Button asChild>
              <Link to="/orders">
                <ArrowLeft /> Back to orders
              </Link>
            </Button>
          </div>
        </Card>
      </PageContainer>
    );
  }

  const data = order.data;
  const meta = orderStatusMeta(data.status);
  const staff = isStaff(user);
  const ownOrder = data.customerId.toLowerCase() === user.id.toLowerCase();
  const refreshAll = () => {
    void order.refetch();
    void payment.refetch();
    void shipment.refetch();
  };

  return (
    <PageContainer>
      <Link to="/orders" className="inline-flex items-center gap-1.5 text-[13px] text-muted-foreground transition-colors hover:text-foreground">
        <ArrowLeft className="size-3.5" aria-hidden /> Orders
      </Link>

      <div className="mt-3 mb-6 flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-3">
            <h1 className="text-[22px] leading-7 font-semibold tracking-[-0.02em]">
              Order <span className="font-mono text-[20px]">#{shortId(data.id)}</span>
            </h1>
            <span aria-live="polite">
              <OrderStatusBadge status={data.status} />
            </span>
          </div>
          <p className="mt-1.5 flex flex-wrap items-center gap-x-2 text-[13px] text-muted-foreground">
            <span>Placed {formatDateTime(data.placedAt)}</span>
            <span aria-hidden>·</span>
            <Tooltip content={formatDateTime(data.updatedAt)}>
              <span>Updated {formatRelative(data.updatedAt)}</span>
            </Tooltip>
            <span aria-hidden>·</span>
            <IdText id={data.id} full className="text-muted-foreground" />
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Button onClick={refreshAll} loading={order.isFetching && !order.isPending} aria-label="Refresh order">
            {!order.isFetching && <RefreshCw />} Refresh
          </Button>
          {canCancel(data.status) && (
            <Button variant="danger-ghost" className="border border-danger/25" onClick={() => setCancelOpen(true)}>
              <Ban /> Cancel order
            </Button>
          )}
        </div>
      </div>

      {(data.status === "Failed" || data.status === "Cancelled") && (
        <div
          role="status"
          className={
            data.status === "Failed"
              ? "mb-6 flex gap-3 rounded-xl border border-danger/20 bg-danger-soft px-4 py-3 text-[13px] text-danger-soft-foreground"
              : "mb-6 flex gap-3 rounded-xl border border-border bg-surface-sunken px-4 py-3 text-[13px] text-muted-foreground"
          }
        >
          <AlertTriangle className="mt-0.5 size-4 shrink-0" aria-hidden />
          <div>
            <p className="font-medium">{data.status === "Failed" ? "This order couldn't be fulfilled" : "This order was cancelled"}</p>
            {data.statusReason && <p className="mt-0.5">{data.statusReason}</p>}
          </div>
        </div>
      )}

      <Card className="mb-6">
        <CardBody className="py-5">
          <OrderProgress status={data.status} history={tracking?.history} />
          <p className="mt-4 text-[13px] text-muted-foreground">{meta.description}</p>
        </CardBody>
      </Card>

      <div className="grid gap-6 lg:grid-cols-3">
        <div className="flex min-w-0 flex-col gap-6 lg:col-span-2">
          <LineItems order={data} />
          <ShipmentCard
            shipment={shipment.data}
            tracking={tracking}
            loading={shipment.isPending}
            error={shipment.error}
            onRetry={() => void shipment.refetch()}
            orderStatus={data.status}
          />
        </div>

        <div className="flex min-w-0 flex-col gap-6">
          <Card>
            <CardHeader title="Customer & delivery" icon={<UserRound />} />
            <CardBody className="flex flex-col gap-4">
              <div>
                <p className="text-xs font-medium text-muted-foreground">Customer</p>
                <div className="mt-1 flex items-center gap-2 text-[13px]">
                  {ownOrder ? <span className="font-medium">You</span> : <IdText id={data.customerId} />}
                </div>
                {staff && (
                  <div className="mt-2 flex flex-wrap gap-x-4 gap-y-1">
                    <Link to={`/orders?customer=${data.customerId}`} className="text-[13px] font-medium text-primary hover:underline">
                      All orders from this customer
                    </Link>
                    {can(user, "access.manage") && !ownOrder && (
                      <Link to={`/access?user=${data.customerId}`} className="inline-flex items-center gap-1 text-[13px] font-medium text-primary hover:underline">
                        <ShieldCheck className="size-3.5" aria-hidden /> Manage roles
                      </Link>
                    )}
                  </div>
                )}
              </div>
              <div className="border-t border-border pt-4">
                <p className="flex items-center gap-1.5 text-xs font-medium text-muted-foreground">
                  <MapPin className="size-3.5" aria-hidden /> Shipping address
                </p>
                <address className="mt-1.5 text-[13px] leading-relaxed not-italic">
                  {data.shippingAddress.street}
                  <br />
                  {data.shippingAddress.postalCode} {data.shippingAddress.city}
                  <br />
                  {data.shippingAddress.country}
                </address>
              </div>
            </CardBody>
          </Card>

          <PaymentCard
            payment={payment.data}
            loading={payment.isPending}
            error={payment.error}
            onRetry={() => void payment.refetch()}
            orderStatus={data.status}
          />

          <Card>
            <CardHeader title="Activity" icon={<History />} description={hub === "live" ? "Updates live" : undefined} />
            <CardBody>
              {tracking && tracking.history.length > 0 ? (
                <OrderTimeline history={tracking.history} reason={data.statusReason} />
              ) : tracking ? (
                <p className="text-[13px] text-muted-foreground">No events recorded yet.</p>
              ) : hub === "offline" ? (
                <p className="text-[13px] text-muted-foreground">The activity history needs live tracking, which is unavailable right now.</p>
              ) : (
                <div className="grid gap-4">
                  {[0, 1, 2].map((i) => (
                    <div key={i} className="flex gap-3">
                      <Skeleton className="size-7 rounded-full" />
                      <div className="flex-1">
                        <Skeleton className="h-3.5 w-28" />
                        <Skeleton className="mt-1.5 h-3 w-20" />
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </CardBody>
          </Card>
        </div>
      </div>

      {cancelOpen && <CancelOrderDialog orderId={data.id} status={data.status} open onOpenChange={setCancelOpen} />}
    </PageContainer>
  );
}
