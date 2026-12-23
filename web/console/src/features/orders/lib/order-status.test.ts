import { describe, expect, it } from "vitest";
import { canCancel, isTerminal, ORDER_STATUSES } from "./order-status";

describe("order status rules (mirror Ordering's state machine)", () => {
  it("offers cancel only before the order ships", () => {
    expect(ORDER_STATUSES.filter(canCancel)).toEqual(["Pending", "StockReserved", "Paid"]);
  });

  it("treats Delivered, Cancelled and Failed as final", () => {
    expect(ORDER_STATUSES.filter(isTerminal)).toEqual(["Delivered", "Cancelled", "Failed"]);
  });
});
