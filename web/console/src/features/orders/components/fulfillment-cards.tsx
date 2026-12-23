import { CreditCard, MapPinned, Truck } from "lucide-react";
import { lazy, Suspense } from "react";
import { DetailList } from "@/components/shared/detail-list";
import { ErrorState } from "@/components/shared/states";
import { IdText } from "@/components/shared/copy-button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { formatDateTime, formatMoney, formatPercent } from "@/lib/format";
import type { OrderStatus, Payment, Shipment } from "@/types/api";
import type { TrackingState } from "../lib/tracking";
import { PaymentStatusBadge, ShipmentStatusBadge } from "./status-badge";

const OrderMap = lazy(() => import("./order-map"));

function Pending({ text }: { text: string }) {
  return <p className="text-[13px] text-muted-foreground">{text}</p>;
}

export function PaymentCard({
  payment,
  loading,
  error,
  onRetry,
  orderStatus,
}: {
  payment: Payment | null | undefined;
  loading: boolean;
  error: unknown;
  onRetry: () => void;
  orderStatus: OrderStatus;
}) {
  return (
    <Card>
      <CardHeader title="Payment" icon={<CreditCard />} actions={payment && <PaymentStatusBadge status={payment.status} />} />
      <CardBody>
        {loading ? (
          <div className="grid gap-3">
            <Skeleton className="h-4 w-2/3" />
            <Skeleton className="h-4 w-1/2" />
          </div>
        ) : error ? (
          <ErrorState error={error} onRetry={onRetry} compact />
        ) : payment ? (
          <DetailList
            items={[
              { label: "Amount", value: <span className="font-medium tabular">{formatMoney(payment.amount, payment.currency)}</span> },
              { label: "Decline reason", value: payment.declineReason, hidden: !payment.declineReason },
              { label: "Processed", value: formatDateTime(payment.createdAt) },
              { label: "Last change", value: formatDateTime(payment.updatedAt), hidden: payment.updatedAt === payment.createdAt },
              { label: "Payment ID", value: <IdText id={payment.id} /> },
            ]}
          />
        ) : (
          <Pending
            text={
              orderStatus === "Pending" || orderStatus === "StockReserved"
                ? "The payment is authorized once stock is reserved."
                : "No payment was taken for this order."
            }
          />
        )}
      </CardBody>
    </Card>
  );
}

export function ShipmentCard({
  shipment,
  tracking,
  loading,
  error,
  onRetry,
  orderStatus,
}: {
  shipment: Shipment | null | undefined;
  tracking: TrackingState | null;
  loading: boolean;
  error: unknown;
  onRetry: () => void;
  orderStatus: OrderStatus;
}) {
  // Live courier data wins over the (older) REST snapshot.
  const progress = tracking?.progress ?? shipment?.progress ?? 0;
  const status = (tracking?.shipmentStatus ?? shipment?.status) as string | undefined;
  const courier: [number, number] | null =
    tracking?.latitude != null && tracking.longitude != null
      ? [tracking.latitude, tracking.longitude]
      : shipment
        ? [shipment.currentLatitude, shipment.currentLongitude]
        : null;
  const trackingNumber = tracking?.trackingNumber ?? shipment?.trackingNumber;

  return (
    <Card className="overflow-hidden">
      <CardHeader
        title="Shipment"
        icon={<Truck />}
        description={trackingNumber ? <span className="font-mono text-xs">{trackingNumber}</span> : undefined}
        actions={status && <ShipmentStatusBadge status={status} />}
      />
      {loading ? (
        <CardBody>
          <Skeleton className="h-56 w-full" />
        </CardBody>
      ) : error ? (
        <CardBody>
          <ErrorState error={error} onRetry={onRetry} compact />
        </CardBody>
      ) : shipment || tracking?.trackingNumber ? (
        <>
          <div className="px-5 pt-4">
            <div className="flex items-center justify-between text-[13px]">
              <span className="text-muted-foreground">
                {status === "Delivered" ? "Delivered" : `To ${shipment?.city ?? "destination"}${shipment ? `, ${shipment.country}` : ""}`}
              </span>
              <span className="font-medium tabular">{formatPercent(progress)}</span>
            </div>
            <div
              className="mt-2 h-2 overflow-hidden rounded-full bg-surface-sunken"
              role="progressbar"
              aria-label="Delivery progress"
              aria-valuemin={0}
              aria-valuemax={100}
              aria-valuenow={Math.round(progress * 100)}
            >
              <div className="h-full rounded-full bg-primary transition-[width] duration-700 ease-out" style={{ width: `${progress * 100}%` }} />
            </div>
          </div>
          <div className="mt-4 h-64 border-t border-border sm:h-72">
            <Suspense fallback={<Skeleton className="h-full w-full rounded-none" />}>
              <OrderMap path={tracking?.path ?? []} courier={courier} />
            </Suspense>
          </div>
          {shipment && (
            <CardBody className="border-t border-border">
              <DetailList
                items={[
                  { label: "Created", value: formatDateTime(shipment.createdAt) },
                  { label: "Delivered", value: shipment.deliveredAt ? formatDateTime(shipment.deliveredAt) : null, hidden: !shipment.deliveredAt },
                  {
                    label: "Contents",
                    value: shipment.items.map((item) => `${item.quantity} × ${item.productName}`).join(", "),
                  },
                ]}
              />
            </CardBody>
          )}
        </>
      ) : (
        <CardBody>
          <div className="flex items-center gap-3 text-[13px] text-muted-foreground">
            <MapPinned className="size-4 shrink-0" aria-hidden />
            {orderStatus === "Cancelled" || orderStatus === "Failed"
              ? "This order didn't ship."
              : "A shipment is created once the payment is authorized. The courier's route appears here live."}
          </div>
        </CardBody>
      )}
    </Card>
  );
}
