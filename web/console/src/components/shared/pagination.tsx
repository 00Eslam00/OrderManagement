import { ChevronLeft, ChevronRight } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { formatNumber } from "@/lib/format";

export function Pagination({
  page,
  pageSize,
  totalCount,
  totalPages,
  onPageChange,
  onPageSizeChange,
  pageSizes = [10, 20, 50, 100],
  noun = "results",
  busy,
}: {
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  onPageChange: (page: number) => void;
  onPageSizeChange?: (size: number) => void;
  pageSizes?: number[];
  noun?: string;
  busy?: boolean;
}) {
  const from = totalCount === 0 ? 0 : (page - 1) * pageSize + 1;
  const to = Math.min(page * pageSize, totalCount);

  return (
    <nav aria-label="Pagination" className="flex flex-col gap-3 border-t border-border px-5 py-3 sm:flex-row sm:items-center sm:justify-between">
      <p className="text-[13px] text-muted-foreground tabular" aria-live="polite">
        {totalCount === 0 ? (
          `No ${noun}`
        ) : (
          <>
            <span className="font-medium text-foreground">{formatNumber(from)}–{formatNumber(to)}</span> of {formatNumber(totalCount)} {noun}
          </>
        )}
      </p>
      <div className="flex items-center gap-2">
        {onPageSizeChange && (
          <div className="flex items-center gap-2 text-[13px] text-muted-foreground">
            <span className="hidden sm:inline">Rows</span>
            <Select value={String(pageSize)} onValueChange={(value) => onPageSizeChange(Number(value))}>
              <SelectTrigger className="h-8 w-[72px]" aria-label="Rows per page">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {pageSizes.map((size) => (
                  <SelectItem key={size} value={String(size)}>
                    {size}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
        )}
        <span className="px-1 text-[13px] text-muted-foreground tabular">
          Page {formatNumber(Math.min(page, Math.max(totalPages, 1)))} of {formatNumber(Math.max(totalPages, 1))}
        </span>
        <Button size="icon-sm" aria-label="Previous page" disabled={page <= 1 || busy} onClick={() => onPageChange(page - 1)}>
          <ChevronLeft />
        </Button>
        <Button size="icon-sm" aria-label="Next page" disabled={page >= totalPages || busy} onClick={() => onPageChange(page + 1)}>
          <ChevronRight />
        </Button>
      </div>
    </nav>
  );
}
