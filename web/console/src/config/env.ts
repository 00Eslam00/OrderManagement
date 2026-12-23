// Build-time configuration. Only VITE_* variables are bundled, and none of them is a secret.

const trimSlash = (value: string) => value.replace(/\/+$/, "");

export const env = {
  /** Gateway base URL as the browser sees it; empty means same origin (proxied /api and /hubs). */
  apiBaseUrl: trimSlash(import.meta.env.VITE_API_BASE_URL ?? ""),
  apiTimeoutMs: Number(import.meta.env.VITE_API_TIMEOUT_MS ?? 15000) || 15000,
} as const;

export const hubUrl = (path: string) => `${env.apiBaseUrl}${path}`;
