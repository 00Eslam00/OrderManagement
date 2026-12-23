// One error type for everything the API client can fail with, so screens never inspect raw responses.

export type ApiErrorKind = "http" | "network" | "timeout" | "aborted";

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  errors?: Record<string, string[]>;
  traceId?: string;
}

export class ApiError extends Error {
  readonly kind: ApiErrorKind;
  readonly status: number;
  /** The backend's machine-readable error code, e.g. "Order.InvalidTransition". */
  readonly code: string | null;
  /** Validation errors keyed by the backend's property path, e.g. "Lines[0].Quantity". */
  readonly fieldErrors: Record<string, string[]>;
  /** Seconds to wait, from Retry-After on a 429. */
  readonly retryAfter: number | null;
  readonly correlationId: string | null;

  constructor(init: {
    kind: ApiErrorKind;
    status?: number;
    message: string;
    code?: string | null;
    fieldErrors?: Record<string, string[]>;
    retryAfter?: number | null;
    correlationId?: string | null;
  }) {
    super(init.message);
    this.name = "ApiError";
    this.kind = init.kind;
    this.status = init.status ?? 0;
    this.code = init.code ?? null;
    this.fieldErrors = init.fieldErrors ?? {};
    this.retryAfter = init.retryAfter ?? null;
    this.correlationId = init.correlationId ?? null;
  }

  get isNotFound() {
    return this.status === 404;
  }

  get isUnauthorized() {
    return this.status === 401;
  }

  get isForbidden() {
    return this.status === 403;
  }

  get isConflict() {
    return this.status === 409;
  }

  get isValidation() {
    return this.status === 400 && Object.keys(this.fieldErrors).length > 0;
  }

  /** Worth retrying automatically: the request may succeed unchanged. */
  get isTransient() {
    return this.kind === "network" || this.kind === "timeout" || this.status >= 500 || this.status === 408;
  }
}

export const isApiError = (error: unknown): error is ApiError => error instanceof ApiError;

/** A message a person can act on. Never a stack trace, never raw server internals. */
export function describeError(error: unknown, fallback = "Something went wrong. Please try again."): string {
  if (!isApiError(error)) return fallback;

  switch (error.kind) {
    case "network":
      return "Can't reach the server. Check your connection and try again.";
    case "timeout":
      return "The server took too long to respond. Please try again.";
    case "aborted":
      return "The request was cancelled.";
  }

  if (error.status === 429) {
    return error.retryAfter
      ? `Too many requests. Try again in ${error.retryAfter} second${error.retryAfter === 1 ? "" : "s"}.`
      : "Too many requests. Please wait a moment and try again.";
  }
  if (error.status === 503) return "This part of the system is temporarily unavailable. Please try again shortly.";
  if (error.status >= 500) return "The server hit an unexpected error. Please try again.";
  if (error.status === 403 && !error.code) return "You don't have permission to do that.";
  return error.message || fallback;
}

/**
 * Maps a backend validation path ("ShippingAddress.Street", "Lines[0].Quantity") to a form field path
 * ("shippingAddress.street", "lines.0.quantity").
 */
export function toFieldPath(serverPath: string): string {
  return serverPath
    .replace(/\[(\d+)\]/g, ".$1")
    .split(".")
    .filter(Boolean)
    .map((segment) => (/^\d+$/.test(segment) ? segment : segment.charAt(0).toLowerCase() + segment.slice(1)))
    .join(".");
}
