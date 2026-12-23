import { describe, expect, it } from "vitest";
import { applyCourierMoved, applyOrderStatus, applyShipmentStatus, fromSnapshot, type Snapshot } from "./tracking";

const orderId = "0193a6f0-0000-7000-8000-000000000001";
const at = (seconds: number) => new Date(Date.UTC(2026, 11, 3, 12, 0, seconds)).toISOString();

const snapshot = (overrides: Partial<Snapshot> = {}): Snapshot => ({
  orderId,
  status: "Paid",
  statusReason: null,
  trackingNumber: null,
  shipmentStatus: null,
  latitude: null,
  longitude: null,
  progress: null,
  locationAt: null,
  history: [
    { kind: "Order", status: "Pending", at: at(0) },
    { kind: "Order", status: "Paid", at: at(2) },
  ],
  ...overrides,
});

describe("fromSnapshot", () => {
  it("starts from the server's current state and timeline", () => {
    const state = fromSnapshot(snapshot({ latitude: 30.05, longitude: 31.24, progress: 0.4, locationAt: at(3) }));

    expect(state.status).toBe("Paid");
    expect(state.statusAt).toBe(at(2));
    expect(state.path).toEqual([[30.05, 31.24]]);
    expect(state.history.map((h) => h.status)).toEqual(["Pending", "Paid"]);
  });
});

describe("applyOrderStatus", () => {
  it("moves the order forward on a newer status", () => {
    const state = applyOrderStatus(fromSnapshot(snapshot()), { orderId, status: "Shipped", reason: null, at: at(5) });

    expect(state.status).toBe("Shipped");
    expect(state.history.map((h) => h.status)).toEqual(["Pending", "Paid", "Shipped"]);
  });

  it("never moves backwards: a late status only fills in the timeline", () => {
    const state = applyOrderStatus(fromSnapshot(snapshot()), { orderId, status: "StockReserved", reason: null, at: at(1) });

    expect(state.status).toBe("Paid");
    expect(state.history.map((h) => h.status)).toEqual(["Pending", "StockReserved", "Paid"]);
  });

  it("ignores a repeated push (delivery is at-least-once)", () => {
    const before = fromSnapshot(snapshot());

    const after = applyOrderStatus(before, { orderId, status: "Paid", reason: null, at: at(2) });

    expect(after).toBe(before);
  });

  it("ignores updates for other orders", () => {
    const before = fromSnapshot(snapshot());

    expect(applyOrderStatus(before, { orderId: "another", status: "Shipped", reason: null, at: at(9) })).toBe(before);
  });
});

describe("applyShipmentStatus", () => {
  it("records the courier journey and tracking number", () => {
    const state = applyShipmentStatus(fromSnapshot(snapshot()), {
      orderId, trackingNumber: "OMS261203ABCD2345", status: "PickedUp", at: at(6),
    });

    expect(state.shipmentStatus).toBe("PickedUp");
    expect(state.trackingNumber).toBe("OMS261203ABCD2345");
    expect(state.history.at(-1)).toEqual({ kind: "Shipment", status: "PickedUp", at: at(6) });
  });
});

describe("applyCourierMoved", () => {
  it("extends the route with newer positions only", () => {
    let state = fromSnapshot(snapshot());
    state = applyCourierMoved(state, { orderId, latitude: 30.05, longitude: 31.24, progress: 0.25, at: at(10) });
    state = applyCourierMoved(state, { orderId, latitude: 30.06, longitude: 31.25, progress: 0.5, at: at(12) });
    const afterLate = applyCourierMoved(state, { orderId, latitude: 30.0, longitude: 31.0, progress: 0.1, at: at(11) });

    expect(afterLate).toBe(state);
    expect(state.progress).toBe(0.5);
    expect(state.path).toEqual([[30.05, 31.24], [30.06, 31.25]]);
  });
});
