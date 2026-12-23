import { BarChart3, Table2 } from "lucide-react";
import { useMemo, useState } from "react";
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis, type TooltipContentProps } from "recharts";
import { Button } from "@/components/ui/button";
import { Card, CardHeader } from "@/components/ui/card";
import { Segmented } from "@/components/ui/segmented";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { formatCompactMoney, formatMoney, formatNumber } from "@/lib/format";
import type { OrderSummary } from "@/types/api";
import { bucketByDay, type DayBucket } from "./use-order-stats";

type Range = "7" | "30" | "90";
type Measure = "orders" | "value";

function ChartTooltip({ active, payload, measure, currency }: TooltipContentProps<number, string> & { measure: Measure; currency: string | null }) {
  const bucket = payload?.[0]?.payload as DayBucket | undefined;
  if (!active || !bucket) return null;
  return (
    <div className="rounded-lg border border-border bg-surface px-3 py-2 text-xs shadow-pop">
      <p className="font-medium text-foreground">{bucket.date.toLocaleDateString(undefined, { weekday: "short", month: "short", day: "numeric" })}</p>
      <p className="mt-1 flex items-center gap-2 text-muted-foreground">
        <span className="size-2 rounded-sm bg-[var(--chart-1)]" aria-hidden />
        {measure === "orders" ? (
          <>
            <span className="font-semibold text-foreground tabular">{formatNumber(bucket.orders)}</span> order{bucket.orders === 1 ? "" : "s"}
          </>
        ) : (
          <span className="font-semibold text-foreground tabular">{formatMoney(bucket.value, currency ?? "USD")}</span>
        )}
      </p>
    </div>
  );
}

/** One measure per chart (count or value), one axis, real data only: the user's own orders. */
export function OrdersChart({ orders, currency, multiCurrency }: { orders: OrderSummary[]; currency: string | null; multiCurrency: boolean }) {
  const [range, setRange] = useState<Range>("30");
  const [measure, setMeasure] = useState<Measure>("orders");
  const [showTable, setShowTable] = useState(false);
  const data = useMemo(() => bucketByDay(orders, Number(range), currency), [orders, range, currency]);
  const total = data.reduce((sum, bucket) => sum + (measure === "orders" ? bucket.orders : bucket.value), 0);
  const days = Number(range);

  return (
    <Card>
      <CardHeader
        title={measure === "orders" ? "Orders placed" : "Order value"}
        description={
          <>
            <span className="font-semibold text-foreground tabular">
              {measure === "orders" ? formatNumber(total) : formatMoney(total, currency ?? "USD")}
            </span>{" "}
            in the last {days} days{measure === "value" ? `, excluding failed and cancelled${multiCurrency ? ` · ${currency} orders only` : ""}` : ""}
          </>
        }
        actions={
          <Button
            variant="ghost"
            size="icon-sm"
            aria-label={showTable ? "Show chart" : "Show as table"}
            aria-pressed={showTable}
            onClick={() => setShowTable(!showTable)}
          >
            {showTable ? <BarChart3 /> : <Table2 />}
          </Button>
        }
      />
      <div className="flex flex-wrap items-center gap-2 px-5 pt-4">
        <Segmented<Measure>
          label="Measure"
          value={measure}
          onChange={setMeasure}
          options={[
            { value: "orders", label: "Orders" },
            { value: "value", label: "Value" },
          ]}
        />
        <Segmented<Range>
          label="Date range"
          value={range}
          onChange={setRange}
          className="ms-auto"
          options={[
            { value: "7", label: "7D" },
            { value: "30", label: "30D" },
            { value: "90", label: "90D" },
          ]}
        />
      </div>
      {showTable ? (
        <div className="mt-3 max-h-64 overflow-y-auto border-t border-border">
          <Table>
            <caption className="sr-only">{measure === "orders" ? "Orders placed per day" : "Order value per day"}</caption>
            <THead>
              <TR>
                <TH scope="col">Day</TH>
                <TH scope="col" className="text-end">{measure === "orders" ? "Orders" : `Value (${currency})`}</TH>
              </TR>
            </THead>
            <TBody>
              {[...data].reverse().map((bucket) => (
                <TR key={bucket.key}>
                  <TD className="h-9">{bucket.date.toLocaleDateString(undefined, { weekday: "short", month: "short", day: "numeric" })}</TD>
                  <TD className="h-9 text-end tabular">{measure === "orders" ? formatNumber(bucket.orders) : formatMoney(bucket.value, currency ?? "USD")}</TD>
                </TR>
              ))}
            </TBody>
          </Table>
        </div>
      ) : (
        <div className="h-64 px-2 pt-4 pb-2" role="img" aria-label={`${measure === "orders" ? "Orders placed" : "Order value"} per day over the last ${days} days. Use the table view for exact values.`}>
          <ResponsiveContainer width="100%" height="100%">
            <BarChart data={data} margin={{ top: 4, right: 12, bottom: 0, left: 0 }} barCategoryGap={days > 30 ? 1 : "22%"}>
              <CartesianGrid vertical={false} stroke="var(--chart-grid)" />
              <XAxis
                dataKey="label"
                tickLine={false}
                axisLine={false}
                tick={{ fill: "var(--chart-axis)", fontSize: 11 }}
                interval={days === 7 ? 0 : days === 30 ? 4 : 14}
                minTickGap={8}
              />
              <YAxis
                allowDecimals={false}
                tickLine={false}
                axisLine={false}
                width={measure === "value" ? 56 : 32}
                tick={{ fill: "var(--chart-axis)", fontSize: 11 }}
                tickFormatter={(value: number) => (measure === "orders" ? formatNumber(value) : formatCompactMoney(value, currency ?? "USD"))}
              />
              <Tooltip
                cursor={{ fill: "var(--surface-sunken)" }}
                content={(props) => <ChartTooltip {...(props as TooltipContentProps<number, string>)} measure={measure} currency={currency} />}
              />
              <Bar dataKey={measure} fill="var(--chart-1)" radius={[4, 4, 0, 0]} maxBarSize={28} isAnimationActive={false} />
            </BarChart>
          </ResponsiveContainer>
        </div>
      )}
    </Card>
  );
}
