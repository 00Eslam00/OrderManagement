import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { bindAuth, buildUrl, request } from "./client";
import { ApiError } from "./errors";

const json = (status: number, body: unknown, headers: Record<string, string> = {}) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { "Content-Type": "application/json", ...headers } });

describe("api client", () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock);
    fetchMock.mockReset();
    bindAuth(null);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("builds query strings and skips empty values", () => {
    expect(buildUrl("/api/v1/orders", { page: 2, pageSize: 20, customerId: undefined, search: "" })).toBe("/api/v1/orders?page=2&pageSize=20");
  });

  it("sends the bearer token and parses JSON", async () => {
    bindAuth({ getAccessToken: () => "t1", refresh: async () => null });
    fetchMock.mockResolvedValueOnce(json(200, { id: "a" }));

    await expect(request("/api/v1/x")).resolves.toEqual({ id: "a" });
    const init = fetchMock.mock.calls[0]![1]!;
    expect((init.headers as Record<string, string>).Authorization).toBe("Bearer t1");
  });

  it("returns undefined for 204", async () => {
    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await expect(request("/api/v1/x", { method: "POST" })).resolves.toBeUndefined();
  });

  it("refreshes once on 401 and retries with the new token", async () => {
    const refresh = vi.fn(async () => "t2");
    bindAuth({ getAccessToken: () => "expired", refresh });
    fetchMock.mockResolvedValueOnce(json(401, { title: "Unauthorized" })).mockResolvedValueOnce(json(200, { ok: true }));

    await expect(request("/api/v1/x")).resolves.toEqual({ ok: true });
    expect(refresh).toHaveBeenCalledTimes(1);
    expect((fetchMock.mock.calls[1]![1]!.headers as Record<string, string>).Authorization).toBe("Bearer t2");
  });

  it("gives up with the 401 when the session can't be refreshed", async () => {
    bindAuth({ getAccessToken: () => "expired", refresh: async () => null });
    fetchMock.mockResolvedValueOnce(json(401, { title: "Unauthorized" }));

    await expect(request("/api/v1/x")).rejects.toMatchObject({ status: 401 });
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("never refreshes for anonymous calls (the auth endpoints)", async () => {
    const refresh = vi.fn(async () => "t2");
    bindAuth({ getAccessToken: () => "t1", refresh });
    fetchMock.mockResolvedValueOnce(json(401, { code: "Identity.InvalidCredentials", detail: "Email or password is incorrect." }));

    await expect(request("/api/v1/auth/login", { method: "POST", authenticated: false })).rejects.toMatchObject({
      code: "Identity.InvalidCredentials",
      message: "Email or password is incorrect.",
    });
    expect(refresh).not.toHaveBeenCalled();
  });

  it("turns validation problems into field errors", async () => {
    fetchMock.mockResolvedValueOnce(
      json(400, {
        title: "One or more validation errors occurred.",
        status: 400,
        code: "Validation.General",
        errors: { "Lines[0].Quantity": ["'Quantity' must be between 1 and 1000."] },
      }),
    );

    const error = (await request("/api/v1/orders", { method: "POST", body: {} }).catch((e: unknown) => e)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.isValidation).toBe(true);
    expect(error.fieldErrors["Lines[0].Quantity"]).toEqual(["'Quantity' must be between 1 and 1000."]);
  });

  it("reads Retry-After on 429", async () => {
    fetchMock.mockResolvedValueOnce(json(429, undefined, { "Retry-After": "12" }));
    await expect(request("/api/v1/x")).rejects.toMatchObject({ status: 429, retryAfter: 12 });
  });

  it("reports network failures and timeouts distinctly", async () => {
    fetchMock.mockRejectedValueOnce(new TypeError("Failed to fetch"));
    await expect(request("/api/v1/x")).rejects.toMatchObject({ kind: "network" });

    fetchMock.mockImplementationOnce(
      (_url, init) =>
        new Promise((_resolve, reject) => {
          init!.signal!.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError")));
        }),
    );
    await expect(request("/api/v1/x", { timeoutMs: 10 })).rejects.toMatchObject({ kind: "timeout" });
  });

  it("reports a caller's cancellation as aborted", async () => {
    const controller = new AbortController();
    fetchMock.mockImplementationOnce(
      (_url, init) =>
        new Promise((_resolve, reject) => {
          init!.signal!.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError")));
        }),
    );
    const pending = request("/api/v1/x", { signal: controller.signal });
    controller.abort();
    await expect(pending).rejects.toMatchObject({ kind: "aborted" });
  });
});
