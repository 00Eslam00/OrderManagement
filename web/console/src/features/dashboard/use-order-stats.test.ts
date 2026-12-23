import { describe, expect, it } from "vitest";
import type { OrderSummary } from "@/types/api";
import { bucketByDay, summarize } from "./use-order-stats";

const order = (overrides: Partial<OrderSummary>): OrderSummary => ({
  id: crypto.randomUUID(),
  status: "Delivered",
  totalAmount: 10,
  currency: "USD",
  itemCount: 1,
  placedAt: new Date().toISOString(),
  updatedAt: new Date().toISOString(),
  ...overrides,
});

describe("summarize", () => {
  it("counts by status and excludes failed and cancelled orders from value", () => {
    const summary = summarize([
      order({ status: "Delivered", totalAmount: 100 }),
      order({ status: "Paid", totalAmount: 50 }),
      order({ status: "Failed", totalAmount: 999 }),
      order({ status: "Cancelled", totalAmount: 999 }),
    ]);
    expect(summary.delivered).toBe(1);
    expect(summary.open).toBe(1);
    expect(summary.unsuccessful).toBe(2);
    expect(summary.value).toBe(150);
  });

  it("never adds different currencies together", () => {
    const summary = summarize([order({ currency: "USD", totalAmount: 5 }), order({ currency: "USD", totalAmount: 5 }), order({ currency: "EUR", totalAmount: 1000 })]);
    expect(summary.primaryCurrency).toBe("USD");
    expect(summary.value).toBe(10);
    expect(summary.otherCurrencies).toEqual(["EUR"]);
  });
});

describe("bucketByDay", () => {
  it("returns one bucket per day, today last, and drops older orders", () => {
    const today = new Date();
    const old = new Date(today);
    old.setDate(today.getDate() - 40);
    const buckets = bucketByDay([order({ placedAt: today.toISOString(), totalAmount: 7 }), order({ placedAt: old.toISOString() })], 7, "USD");

    expect(buckets).toHaveLength(7);
    expect(buckets.at(-1)).toMatchObject({ orders: 1, value: 7 });
    expect(buckets.reduce((sum, b) => sum + b.orders, 0)).toBe(1);
  });
});
