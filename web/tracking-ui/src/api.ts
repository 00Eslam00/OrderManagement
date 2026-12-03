// Thin client for the gateway. Paths are relative: Vite proxies /api and /hubs to the gateway in development.

export interface Session {
  accessToken: string;
  refreshToken: string;
  accessTokenExpiresAt: string;
}

export interface OrderSummary {
  id: string;
  status: string;
  totalAmount: number;
  currency: string;
  itemCount: number;
  placedAt: string;
}

export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
  ) {
    super(message);
  }
}

async function send<T>(path: string, init: RequestInit = {}, token?: string): Promise<T> {
  const response = await fetch(path, {
    ...init,
    headers: {
      "Content-Type": "application/json",
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
      ...init.headers,
    },
  });

  if (!response.ok) {
    // Problem details carry a human-readable "detail" and a machine-readable "code".
    const problem = await response.json().catch(() => null);
    throw new ApiError(response.status, problem?.detail ?? problem?.title ?? `Request failed (${response.status})`);
  }

  return response.status === 204 ? (undefined as T) : ((await response.json()) as T);
}

export const login = (email: string, password: string) =>
  send<Session>("/api/v1/auth/login", { method: "POST", body: JSON.stringify({ email, password }) });

export const register = (email: string, password: string, fullName: string) =>
  send<{ id: string }>("/api/v1/auth/register", { method: "POST", body: JSON.stringify({ email, password, fullName }) });

export const myOrders = (token: string) =>
  send<{ items: OrderSummary[] }>("/api/v1/orders?page=1&pageSize=20", {}, token).then((page) => page.items);
