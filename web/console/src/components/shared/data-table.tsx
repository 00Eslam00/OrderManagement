import {
  flexRender,
  getCoreRowModel,
  useReactTable,
  type ColumnDef,
  type Row,
  type VisibilityState,
} from "@tanstack/react-table";
import { Columns3 } from "lucide-react";
import { useState, type ReactNode } from "react";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { cn } from "@/lib/utils";
import { ErrorState } from "./states";

export interface ColumnMeta {
  align?: "start" | "end" | "center";
  /** Shown in the column picker; columns without it can't be hidden. */
  label?: string;
  className?: string;
  skeletonWidth?: string;
}

/**
 * Server-paginated table: it renders exactly the rows it is given (the backend pages and sorts). Rows can be
 * clickable (with a real link inside for keyboard and middle-click users) and columns can be hidden.
 */
export function DataTable<T>({
  columns,
  data,
  loading,
  error,
  onRetry,
  empty,
  onRowClick,
  getRowId,
  skeletonRows = 8,
  initialVisibility,
  toolbar,
  footer,
  rowClassName,
  caption,
  columnPicker = true,
}: {
  columns: ColumnDef<T, unknown>[];
  data: T[] | undefined;
  loading?: boolean;
  error?: unknown;
  onRetry?: () => void;
  empty?: ReactNode;
  onRowClick?: (row: T) => void;
  getRowId?: (row: T) => string;
  skeletonRows?: number;
  initialVisibility?: VisibilityState;
  toolbar?: ReactNode;
  footer?: ReactNode;
  rowClassName?: (row: Row<T>) => string | undefined;
  caption: string;
  columnPicker?: boolean;
}) {
  const [columnVisibility, setColumnVisibility] = useState<VisibilityState>(initialVisibility ?? {});

  // TanStack Table returns non-memoizable functions, so the React Compiler skips this component (by design).
  // eslint-disable-next-line react-hooks/incompatible-library
  const table = useReactTable({
    data: data ?? [],
    columns,
    state: { columnVisibility },
    onColumnVisibilityChange: setColumnVisibility,
    getCoreRowModel: getCoreRowModel(),
    getRowId: getRowId ? (row) => getRowId(row) : undefined,
    manualPagination: true,
  });

  const hideable = columnPicker ? table.getAllLeafColumns().filter((column) => (column.columnDef.meta as ColumnMeta | undefined)?.label) : [];
  const visibleColumns = table.getVisibleLeafColumns();
  const alignClass = (meta?: ColumnMeta) => (meta?.align === "end" ? "text-end" : meta?.align === "center" ? "text-center" : undefined);

  const showSkeleton = loading && !data;
  const showError = !!error && !data;
  const isEmpty = !showSkeleton && !showError && data?.length === 0;

  return (
    <div>
      {(toolbar || hideable.length > 0) && (
        <div className="flex flex-col gap-3 border-b border-border px-5 py-3 sm:flex-row sm:items-center">
          <div className="flex min-w-0 flex-1 flex-wrap items-center gap-2">{toolbar}</div>
          {hideable.length > 0 && (
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button size="sm" variant="ghost" className="self-start sm:self-auto">
                  <Columns3 /> Columns
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent>
                <DropdownMenuLabel>Visible columns</DropdownMenuLabel>
                <DropdownMenuSeparator />
                {hideable.map((column) => (
                  <DropdownMenuCheckboxItem
                    key={column.id}
                    checked={column.getIsVisible()}
                    onCheckedChange={(checked) => column.toggleVisibility(!!checked)}
                    onSelect={(event) => event.preventDefault()}
                  >
                    {(column.columnDef.meta as ColumnMeta).label}
                  </DropdownMenuCheckboxItem>
                ))}
              </DropdownMenuContent>
            </DropdownMenu>
          )}
        </div>
      )}

      {showError ? (
        <ErrorState error={error} onRetry={onRetry} />
      ) : isEmpty ? (
        empty
      ) : (
        <Table aria-busy={loading || undefined}>
          <caption className="sr-only">{caption}</caption>
          <THead>
            {table.getHeaderGroups().map((group) => (
              <TR key={group.id}>
                {group.headers.map((header) => {
                  const meta = header.column.columnDef.meta as ColumnMeta | undefined;
                  return (
                    <TH key={header.id} scope="col" className={cn(alignClass(meta), meta?.className)}>
                      {header.isPlaceholder ? null : flexRender(header.column.columnDef.header, header.getContext())}
                    </TH>
                  );
                })}
              </TR>
            ))}
          </THead>
          <TBody>
            {showSkeleton
              ? Array.from({ length: skeletonRows }, (_, index) => (
                  <TR key={index}>
                    {visibleColumns.map((column) => {
                      const meta = column.columnDef.meta as ColumnMeta | undefined;
                      return (
                        <TD key={column.id} className={cn(alignClass(meta), meta?.className)}>
                          <Skeleton className={cn("h-3.5", meta?.align === "end" && "ms-auto", meta?.skeletonWidth ?? "w-20")} />
                        </TD>
                      );
                    })}
                  </TR>
                ))
              : table.getRowModel().rows.map((row) => (
                  <TR
                    key={row.id}
                    onClick={onRowClick ? (event) => {
                      // Let inner links, buttons and menus handle their own clicks.
                      if ((event.target as HTMLElement).closest("a,button,[role=menuitem],input")) return;
                      if (window.getSelection()?.toString()) return;
                      onRowClick(row.original);
                    } : undefined}
                    className={cn(onRowClick && "cursor-pointer", "hover:[&>td]:bg-surface-muted", rowClassName?.(row))}
                  >
                    {row.getVisibleCells().map((cell) => {
                      const meta = cell.column.columnDef.meta as ColumnMeta | undefined;
                      return (
                        <TD key={cell.id} className={cn(alignClass(meta), meta?.className, "transition-colors")}>
                          {flexRender(cell.column.columnDef.cell, cell.getContext())}
                        </TD>
                      );
                    })}
                  </TR>
                ))}
          </TBody>
        </Table>
      )}
      {footer}
    </div>
  );
}
