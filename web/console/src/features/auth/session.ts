import { bindAuth } from "@/services/api/client";
import { isApiError } from "@/services/api/errors";
import { authService } from "@/services/auth.service";
import type { TokenPair, UserProfile } from "@/types/api";

/**
 * The signed-in session, outside React so the API client and the SignalR hub can read the current token.
 *
 * - The access token (15 min) lives in memory only.
 * - The refresh token sits in sessionStorage: a reload keeps this tab signed in, closing the tab ends it, and it is
 *   never shared with other tabs. Identity rotates it on every refresh and revokes the whole session if an old one is
 *   replayed, so the window for a stolen copy is short. The backend has no HttpOnly-cookie flow to use instead.
 * - Refreshes are single-flight: concurrent 401s share one call, which matters because a rotated token is single-use.
 */

export type SessionStatus = "initializing" | "anonymous" | "authenticated";
export type SignOutReason = "signed-out" | "expired" | "revoked";

export interface SessionState {
  status: SessionStatus;
  user: UserProfile | null;
  accessTokenExpiresAt: string | null;
  /** Why the last session ended, shown on the sign-in page. */
  endedBecause: SignOutReason | null;
}

const REFRESH_KEY = "oms.session.refresh";
const RENEW_BEFORE_MS = 60_000;

let accessToken: string | null = null;
let refreshToken: string | null = readStoredRefreshToken();
let refreshing: Promise<string | null> | null = null;
let renewTimer: ReturnType<typeof setTimeout> | null = null;

let state: SessionState = {
  status: refreshToken ? "initializing" : "anonymous",
  user: null,
  accessTokenExpiresAt: null,
  endedBecause: null,
};

const listeners = new Set<() => void>();
const endListeners = new Set<(reason: SignOutReason) => void>();

function readStoredRefreshToken(): string | null {
  try {
    return sessionStorage.getItem(REFRESH_KEY);
  } catch {
    return null;
  }
}

function storeRefreshToken(token: string | null) {
  refreshToken = token;
  try {
    if (token) sessionStorage.setItem(REFRESH_KEY, token);
    else sessionStorage.removeItem(REFRESH_KEY);
  } catch {
    // Storage unavailable (private mode quotas): the session simply won't survive a reload.
  }
}

function setState(next: Partial<SessionState>) {
  state = { ...state, ...next };
  listeners.forEach((listener) => listener());
}

function scheduleRenewal(expiresAt: string) {
  if (renewTimer) clearTimeout(renewTimer);
  const delay = Math.max(5_000, Date.parse(expiresAt) - Date.now() - RENEW_BEFORE_MS);
  renewTimer = setTimeout(() => void refreshSession(), delay);
}

function applyTokens(pair: TokenPair) {
  accessToken = pair.accessToken;
  storeRefreshToken(pair.refreshToken);
  scheduleRenewal(pair.accessTokenExpiresAt);
}

function end(reason: SignOutReason) {
  if (renewTimer) clearTimeout(renewTimer);
  renewTimer = null;
  accessToken = null;
  storeRefreshToken(null);
  const wasSignedIn = state.status !== "anonymous";
  setState({ status: "anonymous", user: null, accessTokenExpiresAt: null, endedBecause: reason });
  if (wasSignedIn) endListeners.forEach((listener) => listener(reason));
}

async function establish(pair: TokenPair) {
  const user = await authService.me(pair.accessToken);
  applyTokens(pair);
  setState({ status: "authenticated", user, accessTokenExpiresAt: pair.accessTokenExpiresAt, endedBecause: null });
  return user;
}

/** Rotates the refresh token. Resolves to the new access token, or null once the session is over. */
export function refreshSession(): Promise<string | null> {
  if (refreshing) return refreshing;
  const current = refreshToken;
  if (!current) return Promise.resolve(null);

  refreshing = (async () => {
    try {
      const pair = await authService.refresh(current);
      // Roles may have changed (they take effect at refresh), so re-read the profile with the new token.
      const user = await authService.me(pair.accessToken);
      applyTokens(pair);
      setState({ status: "authenticated", user, accessTokenExpiresAt: pair.accessTokenExpiresAt });
      return pair.accessToken;
    } catch (error) {
      if (isApiError(error) && error.status === 401) {
        end(error.code === "Identity.RefreshTokenReused" ? "revoked" : "expired");
        return null;
      }
      // Network failure or rate limit: keep the session and try again shortly, unless it is already unusable.
      if (state.status === "initializing") {
        setState({ status: "anonymous", endedBecause: null });
      } else {
        renewTimer = setTimeout(() => void refreshSession(), 15_000);
      }
      return accessToken;
    } finally {
      refreshing = null;
    }
  })();

  return refreshing;
}

export async function signIn(email: string, password: string) {
  return establish(await authService.login(email, password));
}

export async function signOut() {
  const token = refreshToken;
  end("signed-out");
  if (token) {
    // Revoke server-side; the local session is already gone, so a failure here changes nothing for the user.
    await authService.logout(token).catch(() => undefined);
  }
}

/** Restores a session from the stored refresh token on page load. */
export async function restoreSession() {
  if (!refreshToken) {
    setState({ status: "anonymous" });
    return;
  }
  await refreshSession();
}

export const getAccessToken = () => accessToken;

export const session = {
  subscribe(listener: () => void) {
    listeners.add(listener);
    return () => void listeners.delete(listener);
  },
  getSnapshot: () => state,
  /** Notified when a session ends (sign-out, expiry, revocation), e.g. to clear cached data. */
  onEnd(listener: (reason: SignOutReason) => void) {
    endListeners.add(listener);
    return () => void endListeners.delete(listener);
  },
};

bindAuth({ getAccessToken, refresh: refreshSession });
