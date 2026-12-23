import type { ColumnDef } from "@tanstack/react-table";
import { Boxes, Info, Plus, SearchX } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { Link, useNavigate, useSearchParams } from "react-router";
import { DataTable } from "@/components/shared/data-table";
import { PageContainer, PageHeader } from "@/components/shared/page-header";
import { Pagination } from "@/components/shared/pagination";
import { SearchInput } from "@/components/shared/search-input";
import { EmptyState } from "@/components/shared/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { Tooltip } from "@/components/ui/tooltip";
import { useProducts } from "@/features/catalog/queries";
import { describeError } from "@/services/api/errors";
import { formatNumber } from "@/lib/format";
import type { Product } from "@/types/api";
import { useStock } from "./queries";
import { StockDialog } from "./stock-dialog";
import { LOW_STOCK_THRESHOLD, StockMeter } from "./stock-meter";

// Inventory has no "list stock items" endpoint, so this page lists catalog products and looks up each visible
// row's stock (GET /stock/{productId}). The page size stays small to respect the gateway's per-user rate limit.
const PAGE_SIZES = [10, 20];

type StockAction = (product: Product, mode: "restock" | "track", onHand?: number) => void;

// Each column reads the same per-row query; TanStack Query dedupes it, so every row costs one request.
function StockNumber({ product, field, strong }: { product: Product; field: "quantityAvailable" | "quantityReserved" | "quantityOnHand"; strong?: boolean }) {
  const stock = useStock(product.id);
  if (stock.isPending) return <Skeleton className="ms-auto h-3.5 w-8" />;
  if (!stock.data) return <span className="text-subtle-foreground">–</span>;
  return <span className={strong ? "font-semibold tabular" : "tabular text-muted-foreground"}>{formatNumber(stock.data[field])}</span>;
}

function StockLevel({ product }: { product: Product }) {
  const stock = useStock(product.id);
  if (!stock.data) return null;
  return <StockMeter className="w-24" onHand={stock.data.quantityOnHand} reserved={stock.data.quantityReserved} />;
}

function StockStatus({ product }: { product: Product }) {
  const stock = useStock(product.id);
  if (stock.isPending) return <Skeleton className="h-5 w-16 rounded-full" />;
  if (stock.error) {
    return (
      <Tooltip content={describeError(stock.error)}>
        <Badge tone="danger">Couldn't load</Badge>
      </Tooltip>
    );
  }
  const item = stock.data;
  if (!item) return <Badge>Not tracked</Badge>;
  if (item.quantityAvailable === 0) return <Badge tone="danger">Out of stock</Badge>;
  if (item.quantityAvailable <= LOW_STOCK_THRESHOLD) return <Badge tone="warning">Low stock</Badge>;
  return <Badge tone="success">In stock</Badge>;
}

function StockActionCell({ product, onAction }: { product: Product; onAction: StockAction }) {
  const stock = useStock(product.id);
  if (stock.isPending) return <Skeleton className="ms-auto h-8 w-20" />;
  if (stock.error) return <Button size="sm" variant="ghost" onClick={() => void stock.refetch()}>Retry</Button>;
  if (!stock.data) {
    return (
      <Button size="sm" onClick={() => onAction(product, "track")} disabled={!product.isActive}>
        Track stock
      </Button>
    );
  }
  const onHand = stock.data.quantityOnHand;
  return (
    <Button size="sm" onClick={() => onAction(product, "restock", onHand)}>
      <Plus /> Restock
    </Button>
  );
}

export function InventoryPage() {
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const search = params.get("q") ?? "";
  const page = Math.max(1, Number(params.get("page")) || 1);
  const pageSize = PAGE_SIZES.includes(Number(params.get("size"))) ? Number(params.get("size")) : 10;
  const products = useProducts({ search, page, pageSize });
  const [dialog, setDialog] = useState<{ product: Product; mode: "restock" | "track"; onHand?: number } | null>(null);
  const openDialog = useCallback<StockAction>((product, mode, onHand) => setDialog({ product, mode, onHand }), []);

  const update = useCallback(
    (next: Record<string, string | number | null>) =>
      setParams((current) => {
        const merged = new URLSearchParams(current);
        for (const [key, value] of Object.entries(next)) {
          if (value === null || value === "") merged.delete(key);
          else merged.set(key, String(value));
        }
        if (merged.get("page") === "1") merged.delete("page");
        if (merged.get("size") === "10") merged.delete("size");
        return merged;
      }),
    [setParams],
  );
  const onSearch = useCallback((value: string) => update({ q: value.trim(), page: null }), [update]);

  const columns = useMemo<ColumnDef<Product, unknown>[]>(
    () => [
      {
        id: "product",
        header: "Product",
        cell: ({ row }) => (
          <div className="min-w-0">
            <Link to={`/products/${row.original.id}`} className="block truncate font-medium hover:text-primary hover:underline">
              {row.original.name}
            </Link>
            <p className="font-mono text-[11.5px] text-muted-foreground">{row.original.sku}</p>
          </div>
        ),
        meta: { skeletonWidth: "w-40" },
      },
      {
        id: "available",
        header: "Available",
        cell: ({ row }) => <StockNumber product={row.original} field="quantityAvailable" strong />,
        meta: { align: "end", skeletonWidth: "w-8" },
      },
      {
        id: "reserved",
        header: "Reserved",
        cell: ({ row }) => <StockNumber product={row.original} field="quantityReserved" />,
        meta: { align: "end", label: "Reserved", className: "hidden sm:table-cell", skeletonWidth: "w-8" },
      },
      {
        id: "onHand",
        header: "On hand",
        cell: ({ row }) => <StockNumber product={row.original} field="quantityOnHand" />,
        meta: { align: "end", label: "On hand", className: "hidden sm:table-cell", skeletonWidth: "w-8" },
      },
      {
        id: "level",
        header: () => <span className="sr-only">Available share</span>,
        cell: ({ row }) => <StockLevel product={row.original} />,
        meta: { className: "hidden w-32 lg:table-cell", skeletonWidth: "w-24" },
      },
      {
        id: "status",
        header: "Status",
        cell: ({ row }) => <StockStatus product={row.original} />,
        meta: { skeletonWidth: "w-16" },
      },
      {
        id: "actions",
        header: () => <span className="sr-only">Actions</span>,
        cell: ({ row }) => <StockActionCell product={row.original} onAction={openDialog} />,
        meta: { align: "end", skeletonWidth: "w-20" },
      },
    ],
    [openDialog],
  );

  return (
    <PageContainer>
      <PageHeader
        title="Inventory"
        description="Stock on hand, held for open orders, and available to sell. Orders reserve stock automatically and release it if they fail or are cancelled."
      />
      <Card>
        <DataTable
          caption="Inventory"
          columns={columns}
          data={products.data?.items}
          loading={products.isPending}
          error={products.error}
          onRetry={() => void products.refetch()}
          getRowId={(product) => product.id}
          onRowClick={(product) => navigate(`/products/${product.id}`)}
          skeletonRows={pageSize}
          toolbar={
            <>
              <SearchInput value={search} onChange={onSearch} placeholder="Search by name or exact SKU…" label="Search inventory" className="w-full sm:w-80" maxLength={100} />
              <Tooltip content="Available = on hand − reserved. Reservations expire if an order doesn't progress.">
                <span className="inline-flex items-center gap-1.5 text-xs text-muted-foreground">
                  <Info className="size-3.5" aria-hidden /> How stock is counted
                </span>
              </Tooltip>
            </>
          }
          empty={
            search ? (
              <EmptyState icon={SearchX} title="No matching products" description="Search looks at product names and exact SKUs." action={<Button onClick={() => update({ q: null })}>Clear search</Button>} />
            ) : (
              <EmptyState icon={Boxes} title="No products to stock" description="Add products to the catalog, then track their stock here." action={<Button asChild><Link to="/products">Go to products</Link></Button>} />
            )
          }
          footer={
            products.data && products.data.totalCount > 0 ? (
              <Pagination
                page={page}
                pageSize={pageSize}
                totalCount={products.data.totalCount}
                totalPages={products.data.totalPages}
                onPageChange={(next) => update({ page: next })}
                onPageSizeChange={(size) => update({ size, page: null })}
                pageSizes={PAGE_SIZES}
                noun="products"
                busy={products.isFetching}
              />
            ) : null
          }
        />
      </Card>
      {dialog && (
        <StockDialog
          productId={dialog.product.id}
          productName={dialog.product.name}
          mode={dialog.mode}
          onHand={dialog.onHand}
          open
          onOpenChange={(open) => !open && setDialog(null)}
        />
      )}
    </PageContainer>
  );
}
