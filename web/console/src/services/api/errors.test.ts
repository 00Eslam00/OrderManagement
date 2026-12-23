import { describe, expect, it } from "vitest";
import { ApiError, describeError, toFieldPath } from "./errors";

describe("toFieldPath", () => {
  it("maps the backend's PascalCase validation paths to form paths", () => {
    expect(toFieldPath("ShippingAddress.Street")).toBe("shippingAddress.street");
    expect(toFieldPath("Lines[0].Quantity")).toBe("lines.0.quantity");
    expect(toFieldPath("Lines[12].Currency")).toBe("lines.12.currency");
    expect(toFieldPath("Reason")).toBe("reason");
  });
});

describe("describeError", () => {
  it("never leaks server internals for 5xx", () => {
    const error = new ApiError({ kind: "http", status: 500, message: "System.NullReferenceException at Foo.Bar()" });
    expect(describeError(error)).toBe("The server hit an unexpected error. Please try again.");
  });

  it("explains rate limits with the wait time", () => {
    expect(describeError(new ApiError({ kind: "http", status: 429, message: "", retryAfter: 1 }))).toMatch(/1 second\./);
  });

  it("shows the server's message for expected failures", () => {
    const error = new ApiError({ kind: "http", status: 409, message: "An order cannot move from Shipped to Cancelled.", code: "Order.InvalidTransition" });
    expect(describeError(error)).toBe("An order cannot move from Shipped to Cancelled.");
  });

  it("falls back for unknown errors", () => {
    expect(describeError(new Error("boom"))).toBe("Something went wrong. Please try again.");
  });
});
