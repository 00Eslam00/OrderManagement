import { Boxes, Plus, Warehouse } from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { EmptyState, ErrorState } from "@/components/shared/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { formatDateTime, formatNumber, formatRelative } from "@/lib/format";
import { shortId } from "@/lib/utils";
import { useStock } from "./queries";
import { StockDialog } from "./stock-dialog";
import { LOW_STOCK_THRESHOLD, StockMeter } from "./stock-meter";

/** Stock levels and active reservations for one product (admin only). */
export function StockPanel({ productId, productName, active }: { productId: string; productName: string; active: boolean }) {
  const stock = useStock(productId);
  const [dialog, setDialog] = useState<"restock" | "track" | null>(null);
  const item = stock.data;

  return (
    <Card>
      <CardHeader
        title="Inventory"
        icon={<Warehouse />}
        description={item ? `Updated ${formatRelative(item.updatedAt)}` : undefined}
        actions={
          item ? (
            <Button size="sm" onClick={() => setDialog("restock")}>
              <Plus /> Restock
            </Button>
          ) : undefined
        }
      />
      {stock.isPending ? (
        <CardBody className="grid grid-cols-3 gap-4">
          {[0, 1, 2].map((i) => (
            <div key={i}>
              <Skeleton className="h-3 w-16" />
              <Skeleton className="mt-2 h-6 w-12" />
            </div>
          ))}
        </CardBody>
      ) : stock.error ? (
        <ErrorState error={stock.error} onRetry={() => void stock.refetch()} compact />
      ) : !item ? (
        <EmptyState
          icon={Boxes}
          compact
          title="Stock isn't tracked yet"
          description="Orders for this product fail until its stock is tracked, because nothing can be reserved."
          action={
            active && (
              <Button variant="primary" size="sm" onClick={() => setDialog("track")}>
                Track stock
              </Button>
            )
          }
        />
      ) : (
        <>
          <CardBody>
            <dl className="grid grid-cols-3 gap-4">
              {[
                ["Available", item.quantityAvailable],
                ["Reserved", item.quantityReserved],
                ["On hand", item.quantityOnHand],
              ].map(([label, value]) => (
                <div key={label as string}>
                  <dt className="text-xs font-medium text-muted-foreground">{label}</dt>
                  <dd className="mt-1 text-xl font-semibold tracking-[-0.01em] tabular">{formatNumber(value as number)}</dd>
                </div>
              ))}
            </dl>
            <StockMeter className="mt-4" onHand={item.quantityOnHand} reserved={item.quantityReserved} />
            {item.quantityAvailable <= LOW_STOCK_THRESHOLD && (
              <Badge tone={item.quantityAvailable === 0 ? "danger" : "warning"} className="mt-3">
                {item.quantityAvailable === 0 ? "Out of stock" : "Low stock"}
              </Badge>
            )}
          </CardBody>
          <div className="border-t border-border">
            <p className="px-5 pt-3.5 pb-2 text-xs font-medium text-muted-foreground">
              Active reservations · {formatNumber(item.reservations.length)}
            </p>
            {item.reservations.length === 0 ? (
              <p className="px-5 pb-4 text-[13px] text-muted-foreground">No stock is held for open orders.</p>
            ) : (
              <Table>
                <caption className="sr-only">Active reservations</caption>
                <THead>
                  <TR>
                    <TH scope="col">Order</TH>
                    <TH scope="col" className="text-end">Qty</TH>
                    <TH scope="col">Reserved</TH>
                    <TH scope="col">Expires</TH>
                  </TR>
                </THead>
                <TBody>
                  {item.reservations.map((reservation) => (
                    <TR key={reservation.orderId}>
                      <TD>
                        <Link to={`/orders/${reservation.orderId}`} className="font-mono text-[12.5px] hover:text-primary hover:underline">
                          #{shortId(reservation.orderId)}
                        </Link>
                      </TD>
                      <TD className="text-end tabular">{formatNumber(reservation.quantity)}</TD>
                      <TD className="text-muted-foreground">{formatDateTime(reservation.reservedAt)}</TD>
                      <TD className="text-muted-foreground">{formatRelative(reservation.expiresAt)}</TD>
                    </TR>
                  ))}
                </TBody>
              </Table>
            )}
          </div>
        </>
      )}
      {dialog && (
        <StockDialog
          productId={productId}
          productName={productName}
          mode={dialog}
          open
          onOpenChange={(open) => !open && setDialog(null)}
          onHand={item?.quantityOnHand}
        />
      )}
    </Card>
  );
}
