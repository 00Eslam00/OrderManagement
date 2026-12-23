import { describe, expect, it } from "vitest";
import { safeNext } from "./safe-next";

describe("safeNext", () => {
  it("keeps in-app paths", () => {
    expect(safeNext("/orders/123?x=1")).toBe("/orders/123?x=1");
  });

  it("refuses other origins", () => {
    for (const next of ["https://evil.example", "//evil.example", "/\\evil.example", "javascript:alert(1)", null, ""]) {
      expect(safeNext(next)).toBe("/");
    }
  });
});
