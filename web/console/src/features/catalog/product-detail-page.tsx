import { ArrowLeft, Ban, Package, Pencil, ShoppingCart } from "lucide-react";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { IdText } from "@/components/shared/copy-button";
import { DetailList } from "@/components/shared/detail-list";
import { PageContainer } from "@/components/shared/page-header";
import { ErrorState } from "@/components/shared/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { useCan } from "@/features/auth/use-session";
import { StockPanel } from "@/features/inventory/stock-panel";
import { formatDateTime, formatMoney } from "@/lib/format";
import { isGuid } from "@/lib/utils";
import { DeactivateProductDialog } from "./deactivate-dialog";
import { ProductFormDialog } from "./product-form-dialog";
import { useProduct } from "./queries";

export function ProductDetailPage() {
  const { id = "" } = useParams();
  const manage = useCan("catalog.manage");
  const product = useProduct(id, isGuid(id));
  const [editing, setEditing] = useState(false);
  const [deactivating, setDeactivating] = useState(false);

  if (!isGuid(id) || product.error) {
    return (
      <PageContainer>
        <Card>
          <ErrorState error={product.error} title="Product not found" onRetry={() => void product.refetch()} />
          <div className="-mt-8 flex justify-center pb-10">
            <Button asChild><Link to="/products"><ArrowLeft /> Back to products</Link></Button>
          </div>
        </Card>
      </PageContainer>
    );
  }

  if (product.isPending) {
    return (
      <PageContainer>
        <Skeleton className="h-4 w-20" />
        <Skeleton className="mt-4 h-7 w-72" />
        <div className="mt-6 grid gap-6 lg:grid-cols-3">
          <Skeleton className="h-56 rounded-xl lg:col-span-2" />
          <Skeleton className="h-56 rounded-xl" />
        </div>
      </PageContainer>
    );
  }

  const data = product.data;

  return (
    <PageContainer>
      <Link to="/products" className="inline-flex items-center gap-1.5 text-[13px] text-muted-foreground transition-colors hover:text-foreground">
        <ArrowLeft className="size-3.5" aria-hidden /> Products
      </Link>
      <div className="mt-3 mb-6 flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
        <div className="flex min-w-0 items-start gap-4">
          <span className="flex size-12 shrink-0 items-center justify-center rounded-xl border border-border bg-surface shadow-card">
            <Package className="size-5 text-muted-foreground" aria-hidden />
          </span>
          <div className="min-w-0">
            <div className="flex flex-wrap items-center gap-3">
              <h1 className="text-[22px] leading-7 font-semibold tracking-[-0.02em]">{data.name}</h1>
              {data.isActive ? <Badge tone="success">Active</Badge> : <Badge>Inactive</Badge>}
            </div>
            <p className="mt-1 font-mono text-[12.5px] text-muted-foreground">{data.sku}</p>
          </div>
        </div>
        <div className="flex flex-wrap gap-2">
          {data.isActive && (
            <Button variant="primary" asChild>
              <Link to={`/orders/new?product=${data.id}`}>
                <ShoppingCart /> Order
              </Link>
            </Button>
          )}
          {manage && data.isActive && (
            <>
              <Button onClick={() => setEditing(true)}>
                <Pencil /> Edit
              </Button>
              <Button variant="danger-ghost" onClick={() => setDeactivating(true)}>
                <Ban /> Deactivate
              </Button>
            </>
          )}
        </div>
      </div>

      <div className="grid gap-6 lg:grid-cols-3">
        <Card className="lg:col-span-2 self-start">
          <CardHeader title="Details" />
          <CardBody className="flex flex-col gap-5">
            <div>
              <p className="text-xs font-medium text-muted-foreground">Price</p>
              <p className="mt-1 text-2xl font-semibold tracking-[-0.02em] tabular">{formatMoney(data.price, data.currency)}</p>
            </div>
            <DetailList
              items={[
                { label: "Description", value: data.description ?? <span className="text-muted-foreground">No description</span> },
                { label: "Currency", value: data.currency },
                { label: "Last updated", value: formatDateTime(data.updatedAt) },
                { label: "Product ID", value: <IdText id={data.id} full /> },
              ]}
            />
          </CardBody>
        </Card>
        {manage && <StockPanel productId={data.id} productName={data.name} active={data.isActive} />}
      </div>

      <ProductFormDialog open={editing} onOpenChange={setEditing} product={data} />
      <DeactivateProductDialog product={deactivating ? data : null} onOpenChange={setDeactivating} />
    </PageContainer>
  );
}
