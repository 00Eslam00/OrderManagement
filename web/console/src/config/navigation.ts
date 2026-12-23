import { Boxes, LayoutDashboard, Package, ShieldCheck, ShoppingCart, type LucideIcon } from "lucide-react";
import { can, type Capability } from "@/features/auth/permissions";
import type { UserProfile } from "@/types/api";

export interface NavItem {
  label: string;
  to: string;
  icon: LucideIcon;
  /** Shown only to users with this capability; the API would refuse everyone else. */
  requires?: Capability;
  end?: boolean;
}

export interface NavSection {
  label: string;
  items: NavItem[];
}

export const NAVIGATION: NavSection[] = [
  {
    label: "Workspace",
    items: [
      { label: "Overview", to: "/", icon: LayoutDashboard, end: true },
      { label: "Orders", to: "/orders", icon: ShoppingCart },
    ],
  },
  {
    label: "Catalog",
    items: [
      { label: "Products", to: "/products", icon: Package },
      { label: "Inventory", to: "/inventory", icon: Boxes, requires: "inventory.manage" },
    ],
  },
  {
    label: "Administration",
    items: [{ label: "Access & roles", to: "/access", icon: ShieldCheck, requires: "access.manage" }],
  },
];

export function navigationFor(user: UserProfile | null): NavSection[] {
  return NAVIGATION.map((section) => ({
    ...section,
    items: section.items.filter((item) => !item.requires || can(user, item.requires)),
  })).filter((section) => section.items.length > 0);
}
