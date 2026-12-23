import type { Role, TokenPair, UserProfile } from "@/types/api";
import { api } from "./api/client";

// Identity: /api/v1/auth/* (anonymous, 10 requests/min per IP at the gateway) and /api/v1/users/*.
export const authService = {
  login: (email: string, password: string) =>
    api.post<TokenPair>("/api/v1/auth/login", { email, password }, { authenticated: false }),

  register: (email: string, password: string, fullName: string) =>
    api.post<{ id: string }>("/api/v1/auth/register", { email, password, fullName }, { authenticated: false }),

  refresh: (refreshToken: string) =>
    api.post<TokenPair>("/api/v1/auth/refresh", { refreshToken }, { authenticated: false }),

  logout: (refreshToken: string) => api.post<void>("/api/v1/auth/logout", { refreshToken }, { authenticated: false }),

  /** Uses an explicit token: called while a session is being established, before it is the current one. */
  me: (accessToken?: string, signal?: AbortSignal) =>
    api.get<UserProfile>("/api/v1/users/me", {
      signal,
      ...(accessToken ? { authenticated: false, headers: { Authorization: `Bearer ${accessToken}` } } : {}),
    }),
};

export const usersService = {
  /** Admin only. Takes effect at the user's next sign-in or session refresh. */
  assignRole: (userId: string, role: Role) => api.post<void>(`/api/v1/users/${userId}/roles`, { role }),
};
