import { env } from "@/config/env";
import { ApiError, type ProblemDetails } from "./errors";

/**
 * The single HTTP client for the gateway. It adds the bearer token, enforces a timeout while honouring the
 * caller's AbortSignal, turns problem details into ApiError, and on a 401 refreshes the session once (shared by
 * every concurrent request) before retrying.
 *
 * Auth is injected rather than imported so the session store can use this client for the auth endpoints themselves.
 */
export interface AuthBinding {
  getAccessToken(): string | null;
  /** Refreshes the session; resolves to the new access token, or null when the session is over. */
  refresh(): Promise<string | null>;
}

let binding: AuthBinding | null = null;

export function bindAuth(next: AuthBinding | null) {
  binding = next;
}

export type Query = Record<string, string | number | boolean | null | undefined>;

export interface RequestOptions {
  method?: "GET" | "POST" | "PUT" | "DELETE";
  query?: Query;
  body?: unknown;
  headers?: Record<string, string>;
  signal?: AbortSignal;
  /** Send the bearer token (default true). The auth endpoints are anonymous. */
  authenticated?: boolean;
  timeoutMs?: number;
}

export function buildUrl(path: string, query?: Query): string {
  const url = `${env.apiBaseUrl}${path}`;
  if (!query) return url;
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(query)) {
    if (value !== undefined && value !== null && value !== "") params.set(key, String(value));
  }
  const qs = params.toString();
  return qs ? `${url}?${qs}` : url;
}

function combineSignals(timeoutMs: number, caller?: AbortSignal) {
  const timeout = new AbortController();
  const timer = setTimeout(() => timeout.abort(new DOMException("Timed out", "TimeoutError")), timeoutMs);
  const signals = caller ? [timeout.signal, caller] : [timeout.signal];
  const signal = typeof AbortSignal.any === "function" ? AbortSignal.any(signals) : timeout.signal;
  if (caller && typeof AbortSignal.any !== "function") {
    caller.addEventListener("abort", () => timeout.abort(caller.reason), { once: true });
  }
  return { signal, timeoutSignal: timeout.signal, dispose: () => clearTimeout(timer) };
}

async function toApiError(response: Response): Promise<ApiError> {
  const problem: ProblemDetails | null = await response
    .json()
    .catch(() => null)
    .then((body) => (body && typeof body === "object" ? (body as ProblemDetails) : null));

  const retryAfterHeader = response.headers.get("Retry-After");
  const retryAfter = retryAfterHeader && /^\d+$/.test(retryAfterHeader) ? Number(retryAfterHeader) : null;

  const fieldErrors = problem?.errors ?? {};
  const firstFieldMessage = Object.values(fieldErrors)[0]?.[0];
  const message =
    problem?.detail ??
    (problem?.errors ? (firstFieldMessage ?? problem.title) : undefined) ??
    problem?.title ??
    `Request failed (${response.status})`;

  return new ApiError({
    kind: "http",
    status: response.status,
    message,
    code: problem?.code ?? null,
    fieldErrors,
    retryAfter,
    correlationId: response.headers.get("X-Correlation-Id"),
  });
}

async function send(path: string, options: RequestOptions, token: string | null): Promise<Response> {
  const { signal, timeoutSignal, dispose } = combineSignals(options.timeoutMs ?? env.apiTimeoutMs, options.signal);
  const headers: Record<string, string> = { Accept: "application/json", ...options.headers };
  if (options.body !== undefined) headers["Content-Type"] = "application/json";
  if (token) headers.Authorization = `Bearer ${token}`;

  try {
    return await fetch(buildUrl(path, options.query), {
      method: options.method ?? "GET",
      headers,
      body: options.body === undefined ? undefined : JSON.stringify(options.body),
      signal,
    });
  } catch (error) {
    if (timeoutSignal.aborted) throw new ApiError({ kind: "timeout", message: "The request timed out." });
    if (options.signal?.aborted) throw new ApiError({ kind: "aborted", message: "The request was cancelled." });
    throw new ApiError({ kind: "network", message: error instanceof Error ? error.message : "Network error" });
  } finally {
    dispose();
  }
}

export async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const authenticated = options.authenticated ?? true;
  let response = await send(path, options, authenticated ? (binding?.getAccessToken() ?? null) : null);

  if (response.status === 401 && authenticated && binding) {
    const token = await binding.refresh();
    if (token) response = await send(path, options, token);
  }

  if (!response.ok) throw await toApiError(response);
  if (response.status === 204) return undefined as T;

  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const api = {
  get: <T>(path: string, options?: Omit<RequestOptions, "method" | "body">) => request<T>(path, { ...options, method: "GET" }),
  post: <T>(path: string, body?: unknown, options?: Omit<RequestOptions, "method" | "body">) =>
    request<T>(path, { ...options, method: "POST", body }),
  put: <T>(path: string, body?: unknown, options?: Omit<RequestOptions, "method" | "body">) =>
    request<T>(path, { ...options, method: "PUT", body }),
  delete: <T>(path: string, options?: Omit<RequestOptions, "method" | "body">) => request<T>(path, { ...options, method: "DELETE" }),
};
