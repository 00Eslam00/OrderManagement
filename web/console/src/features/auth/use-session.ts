import { useSyncExternalStore } from "react";
import { can, type Capability } from "./permissions";
import { session } from "./session";

export function useSession() {
  return useSyncExternalStore(session.subscribe, session.getSnapshot, session.getSnapshot);
}

export function useCurrentUser() {
  const { user } = useSession();
  if (!user) throw new Error("useCurrentUser is only valid inside an authenticated route.");
  return user;
}

export function useCan(capability: Capability) {
  return can(useSession().user, capability);
}
