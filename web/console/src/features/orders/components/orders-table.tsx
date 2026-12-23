import type { ColumnDef } from "@tanstack/react-table";
import { Ban, Copy, ExternalLink, MoreHorizontal } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { Link, useNavigate } from "react-router";
import { toast } from "sonner";
import { DataTable } from "@/components/shared/data-table";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Tooltip } from "@/components/ui/tooltip";
import { formatDateTime, formatMoney, formatNumber, formatRelative } from "@/lib/format";
import { shortId } from "@/lib/utils";
import type { OrderSummary } from "@/types/api";
import { canCancel } from "../lib/order-status";
import { CancelOrderDialog } from "./cancel-order-dialog";
import { OrderStatusBadge } from "./status-badge";

export function OrdersTable({
  orders,
  loading,
  error,
  onRetry,
  empty,
  footer,
  toolbar,
  compact,
}: {
  orders: OrderSummary[] | undefined;
  loading?: boolean;
  error?: unknown;
  onRetry?: () => void;
  empty?: ReactNode;
  footer?: ReactNode;
  toolbar?: ReactNode;
  compact?: boolean;
}) {
  const navigate = useNavigate();
  const [cancelling, setCancelling] = useState<OrderSummary | null>(null);

  const columns = useMemo<ColumnDef<OrderSummary, unknown>[]>(
    () => [
      {
        id: "order",
        header: "Order",
        cell: ({ row }) => (
          <Link
            to={`/orders/${row.original.id}`}
            className="font-mono text-[12.5px] font-medium text-foreground hover:text-primary hover:underline"
            title={row.original.id}
          >
            #{shortId(row.original.id)}
          </Link>
        ),
        meta: { skeletonWidth: "w-20" },
      },
      {
        id: "placed",
        header: "Placed",
        cell: ({ row }) => (
          <Tooltip content={formatDateTime(row.original.placedAt)}>
            <span className="whitespace-nowrap text-foreground">{formatDateTime(row.original.placedAt)}</span>
          </Tooltip>
        ),
        meta: { label: "Placed", skeletonWidth: "w-32" },
      },
      {
        id: "status",
        header: "Status",
        cell: ({ row }) => <OrderStatusBadge status={row.original.status} withTooltip />,
        meta: { skeletonWidth: "w-24" },
      },
      {
        id: "items",
        header: "Items",
        cell: ({ row }) => <span className="tabular text-muted-foreground">{formatNumber(row.original.itemCount)}</span>,
        meta: { align: "end", label: "Items", skeletonWidth: "w-8" },
      },
      {
        id: "total",
        header: "Total",
        cell: ({ row }) => (
          <span className="font-medium tabular whitespace-nowrap text-foreground">{formatMoney(row.original.totalAmount, row.original.currency)}</span>
        ),
        meta: { align: "end", skeletonWidth: "w-16" },
      },
      {
        id: "updated",
        header: "Last update",
        cell: ({ row }) => (
          <Tooltip content={formatDateTime(row.original.updatedAt)}>
            <span className="whitespace-nowrap text-muted-foreground">{formatRelative(row.original.updatedAt)}</span>
          </Tooltip>
        ),
        meta: { label: "Last update", className: "hidden md:table-cell", skeletonWidth: "w-16" },
      },
      {
        id: "actions",
        header: () => <span className="sr-only">Actions</span>,
        cell: ({ row }) => (
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="ghost" size="icon-sm" aria-label={`Actions for order ${shortId(row.original.id)}`} className="opacity-70 group-hover/row:opacity-100">
                <MoreHorizontal />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent>
              <DropdownMenuItem onSelect={() => navigate(`/orders/${row.original.id}`)}>
                <ExternalLink /> View details
              </DropdownMenuItem>
              <DropdownMenuItem
                onSelect={() => void navigator.clipboard.writeText(row.original.id).then(() => toast.success("Order ID copied"))}
              >
                <Copy /> Copy order ID
              </DropdownMenuItem>
              {canCancel(row.original.status) && (
                <>
                  <DropdownMenuSeparator />
                  <DropdownMenuItem destructive onSelect={() => setCancelling(row.original)}>
                    <Ban /> Cancel order
                  </DropdownMenuItem>
                </>
              )}
            </DropdownMenuContent>
          </DropdownMenu>
        ),
        meta: { align: "end", className: "w-12", skeletonWidth: "w-6" },
      },
    ],
    [navigate],
  );

  return (
    <>
      <DataTable
        caption="Orders"
        columns={compact ? columns.filter((c) => c.id !== "updated" && c.id !== "items") : columns}
        data={orders}
        loading={loading}
        error={error}
        onRetry={onRetry}
        empty={empty}
        footer={footer}
        toolbar={toolbar}
        getRowId={(order) => order.id}
        onRowClick={(order) => navigate(`/orders/${order.id}`)}
        skeletonRows={compact ? 5 : 8}
        columnPicker={!compact}
      />
      {cancelling && (
        <CancelOrderDialog
          orderId={cancelling.id}
          status={cancelling.status}
          open={!!cancelling}
          onOpenChange={(open) => !open && setCancelling(null)}
        />
      )}
    </>
  );
}
