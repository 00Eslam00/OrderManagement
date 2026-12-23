import type { Role, UserProfile } from "@/types/api";

// Mirrors the backend's policies (BuildingBlocks.Web AuthorizationPolicies + ICurrentUser extensions). The server
// enforces them regardless; the UI uses them only to avoid offering what would be refused.

export const hasRole = (user: UserProfile | null, role: Role) => !!user?.roles.includes(role);

/** Support and admin may see and cancel every customer's orders, payments and shipments. */
export const isStaff = (user: UserProfile | null) => hasRole(user, "admin") || hasRole(user, "support");

export const isAdmin = (user: UserProfile | null) => hasRole(user, "admin");

export type Capability =
  | "orders.viewAny"
  | "orders.place"
  | "catalog.manage"
  | "inventory.manage"
  | "access.manage";

export function can(user: UserProfile | null, capability: Capability): boolean {
  if (!user) return false;
  switch (capability) {
    case "orders.place":
      return true;
    case "orders.viewAny":
      return isStaff(user);
    case "catalog.manage":
    case "inventory.manage":
    case "access.manage":
      return isAdmin(user);
  }
}

export function primaryRoleLabel(user: UserProfile | null): string {
  if (hasRole(user, "admin")) return "Administrator";
  if (hasRole(user, "support")) return "Support";
  return "Customer";
}
