import type { ColumnDef } from "@tanstack/react-table";
import { Ban, ExternalLink, MoreHorizontal, Package, Pencil, Plus, SearchX, ShoppingCart } from "lucide-react";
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
import { Checkbox } from "@/components/ui/checkbox";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Label } from "@/components/ui/label";
import { Tooltip } from "@/components/ui/tooltip";
import { useCan } from "@/features/auth/use-session";
import { formatDateTime, formatMoney, formatRelative } from "@/lib/format";
import type { Product } from "@/types/api";
import { DeactivateProductDialog } from "./deactivate-dialog";
import { ProductFormDialog } from "./product-form-dialog";
import { useProducts } from "./queries";

function clampInt(raw: string | null, fallback: number, min: number, max: number) {
  const value = Number(raw);
  return Number.isInteger(value) && value >= min && value <= max ? value : fallback;
}

export function ProductsPage() {
  const navigate = useNavigate();
  const manage = useCan("catalog.manage");
  const [params, setParams] = useSearchParams();
  const search = params.get("q") ?? "";
  const includeInactive = manage && params.get("inactive") === "1";
  const page = clampInt(params.get("page"), 1, 1, 100_000);
  const pageSize = clampInt(params.get("size"), 20, 1, 100);

  const products = useProducts({ search, includeInactive, page, pageSize });
  const [editing, setEditing] = useState<Product | null>(null);
  const [creating, setCreating] = useState(false);
  const [deactivating, setDeactivating] = useState<Product | null>(null);

  const update = useCallback(
    (next: Record<string, string | number | null>) => {
      setParams((current) => {
        const merged = new URLSearchParams(current);
        for (const [key, value] of Object.entries(next)) {
          if (value === null || value === "") merged.delete(key);
          else merged.set(key, String(value));
        }
        if (merged.get("page") === "1") merged.delete("page");
        if (merged.get("size") === "20") merged.delete("size");
        return merged;
      });
    },
    [setParams],
  );
  const onSearch = useCallback((value: string) => update({ q: value.trim(), page: null }), [update]);

  const columns = useMemo<ColumnDef<Product, unknown>[]>(
    () => [
      {
        id: "name",
        header: "Product",
        cell: ({ row }) => (
          <div className="flex min-w-0 items-center gap-3">
            <span className="flex size-8 shrink-0 items-center justify-center rounded-lg border border-border bg-surface-muted">
              <Package className="size-4 text-muted-foreground" aria-hidden />
            </span>
            <div className="min-w-0">
              <Link to={`/products/${row.original.id}`} className="block truncate font-medium text-foreground hover:text-primary hover:underline">
                {row.original.name}
              </Link>
              {row.original.description && <p className="max-w-md truncate text-xs text-muted-foreground">{row.original.description}</p>}
            </div>
          </div>
        ),
        meta: { skeletonWidth: "w-48" },
      },
      {
        id: "sku",
        header: "SKU",
        cell: ({ row }) => <span className="font-mono text-[12px] text-muted-foreground">{row.original.sku}</span>,
        meta: { label: "SKU", skeletonWidth: "w-28" },
      },
      {
        id: "status",
        header: "Status",
        cell: ({ row }) => (row.original.isActive ? <Badge tone="success">Active</Badge> : <Badge>Inactive</Badge>),
        meta: { label: "Status", skeletonWidth: "w-14" },
      },
      {
        id: "price",
        header: "Price",
        cell: ({ row }) => <span className="font-medium tabular whitespace-nowrap">{formatMoney(row.original.price, row.original.currency)}</span>,
        meta: { align: "end", skeletonWidth: "w-16" },
      },
      {
        id: "updated",
        header: "Updated",
        cell: ({ row }) => (
          <Tooltip content={formatDateTime(row.original.updatedAt)}>
            <span className="whitespace-nowrap text-muted-foreground">{formatRelative(row.original.updatedAt)}</span>
          </Tooltip>
        ),
        meta: { label: "Updated", className: "hidden md:table-cell", skeletonWidth: "w-16" },
      },
      {
        id: "actions",
        header: () => <span className="sr-only">Actions</span>,
        cell: ({ row }) => (
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="ghost" size="icon-sm" aria-label={`Actions for ${row.original.name}`} className="opacity-70 group-hover/row:opacity-100">
                <MoreHorizontal />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent>
              <DropdownMenuItem onSelect={() => navigate(`/products/${row.original.id}`)}>
                <ExternalLink /> View details
              </DropdownMenuItem>
              {row.original.isActive && (
                <DropdownMenuItem onSelect={() => navigate(`/orders/new?product=${row.original.id}`)}>
                  <ShoppingCart /> Order this product
                </DropdownMenuItem>
              )}
              {manage && row.original.isActive && (
                <>
                  <DropdownMenuItem onSelect={() => setEditing(row.original)}>
                    <Pencil /> Edit
                  </DropdownMenuItem>
                  <DropdownMenuSeparator />
                  <DropdownMenuItem destructive onSelect={() => setDeactivating(row.original)}>
                    <Ban /> Deactivate
                  </DropdownMenuItem>
                </>
              )}
            </DropdownMenuContent>
          </DropdownMenu>
        ),
        meta: { align: "end", className: "w-12", skeletonWidth: "w-6" },
      },
    ],
    [manage, navigate],
  );

  return (
    <PageContainer>
      <PageHeader
        title="Products"
        description={manage ? "The catalog customers order from. Changes to prices apply to new orders only." : "Browse the catalog and start an order."}
        actions={
          manage && (
            <Button variant="primary" onClick={() => setCreating(true)}>
              <Plus /> New product
            </Button>
          )
        }
      />
      <Card>
        <DataTable
          caption="Products"
          columns={columns}
          data={products.data?.items}
          loading={products.isPending}
          error={products.error}
          onRetry={() => void products.refetch()}
          getRowId={(product) => product.id}
          onRowClick={(product) => navigate(`/products/${product.id}`)}
          rowClassName={(row) => (row.original.isActive ? undefined : "opacity-60")}
          toolbar={
            <>
              <SearchInput value={search} onChange={onSearch} placeholder="Search by name or exact SKU…" label="Search products" className="w-full sm:w-80" maxLength={100} />
              {manage && (
                <div className="flex items-center gap-2 ps-1">
                  <Checkbox id="include-inactive" checked={includeInactive} onCheckedChange={(checked) => update({ inactive: checked ? "1" : null, page: null })} />
                  <Label htmlFor="include-inactive" className="font-normal text-muted-foreground">Include inactive</Label>
                </div>
              )}
            </>
          }
          empty={
            search ? (
              <EmptyState
                icon={SearchX}
                title="No matching products"
                description={`Nothing matches “${search}”. Search looks at product names and exact SKUs.`}
                action={<Button onClick={() => update({ q: null, page: null })}>Clear search</Button>}
              />
            ) : (
              <EmptyState
                icon={Package}
                title="No products yet"
                description={manage ? "Add the first product to the catalog." : "Products appear here once an administrator adds them."}
                action={manage && <Button variant="primary" onClick={() => setCreating(true)}><Plus /> New product</Button>}
              />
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
                noun="products"
                busy={products.isFetching}
              />
            ) : null
          }
        />
      </Card>

      <ProductFormDialog open={creating} onOpenChange={setCreating} onCreated={(id) => navigate(`/products/${id}`)} />
      <ProductFormDialog open={!!editing} onOpenChange={(open) => !open && setEditing(null)} product={editing ?? undefined} />
      <DeactivateProductDialog product={deactivating} onOpenChange={(open) => !open && setDeactivating(null)} />
    </PageContainer>
  );
}
