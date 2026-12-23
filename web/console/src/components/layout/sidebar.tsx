import { PanelLeftClose, PanelLeftOpen, Plus } from "lucide-react";
import { NavLink } from "react-router";
import { Tooltip } from "@/components/ui/tooltip";
import { navigationFor } from "@/config/navigation";
import { useCurrentUser } from "@/features/auth/use-session";
import { cn } from "@/lib/utils";
import { Logo } from "./logo";
import { UserMenu } from "./user-menu";

export function SidebarNav({ collapsed, onNavigate }: { collapsed?: boolean; onNavigate?: () => void }) {
  const user = useCurrentUser();
  const sections = navigationFor(user);

  return (
    <nav aria-label="Main" className="flex flex-1 flex-col gap-5 overflow-y-auto px-3 py-4">
      <Tooltip content={collapsed ? "New order" : null} side="right">
        <NavLink
          to="/orders/new"
          onClick={onNavigate}
          className={cn(
            "flex h-9 items-center gap-2 rounded-lg bg-primary px-3 text-[13px] font-medium text-primary-foreground shadow-xs transition-colors hover:bg-primary-hover",
            collapsed && "justify-center px-0",
          )}
        >
          <Plus className="size-4" aria-hidden />
          {!collapsed && "New order"}
          {collapsed && <span className="sr-only">New order</span>}
        </NavLink>
      </Tooltip>

      {sections.map((section) => (
        <div key={section.label}>
          {collapsed ? (
            <div className="mx-auto mb-2 h-px w-5 bg-border" aria-hidden />
          ) : (
            <p className="mb-1.5 px-2.5 text-[11px] font-medium tracking-[0.04em] text-subtle-foreground uppercase">{section.label}</p>
          )}
          <ul className="flex flex-col gap-0.5">
            {section.items.map((item) => (
              <li key={item.to}>
                <Tooltip content={collapsed ? item.label : null} side="right">
                  <NavLink
                    to={item.to}
                    end={item.end}
                    onClick={onNavigate}
                    className={({ isActive }) =>
                      cn(
                        "group relative flex h-8 items-center gap-2.5 rounded-md px-2.5 text-[13px] font-medium transition-colors",
                        collapsed && "justify-center px-0",
                        isActive
                          ? "bg-primary-soft text-primary-soft-foreground"
                          : "text-muted-foreground hover:bg-surface-sunken hover:text-foreground",
                      )
                    }
                  >
                    {({ isActive }) => (
                      <>
                        {isActive && <span className="absolute inset-y-1.5 -start-3 w-[3px] rounded-e-full bg-primary" aria-hidden />}
                        <item.icon className={cn("size-4 shrink-0", isActive ? "text-primary" : "text-subtle-foreground group-hover:text-muted-foreground")} aria-hidden />
                        {collapsed ? <span className="sr-only">{item.label}</span> : item.label}
                      </>
                    )}
                  </NavLink>
                </Tooltip>
              </li>
            ))}
          </ul>
        </div>
      ))}
    </nav>
  );
}

export function Sidebar({ collapsed, onToggle }: { collapsed: boolean; onToggle: () => void }) {
  return (
    <aside
      className={cn(
        "sticky top-0 hidden h-dvh shrink-0 flex-col border-e border-border bg-sidebar transition-[width] duration-200 lg:flex",
        collapsed ? "w-[68px]" : "w-[248px]",
      )}
    >
      <div className={cn("flex h-14 items-center border-b border-border px-4", collapsed && "justify-center px-0")}>
        <NavLink to="/" aria-label="OMS Console home">
          <Logo collapsed={collapsed} />
        </NavLink>
      </div>
      <SidebarNav collapsed={collapsed} />
      <div className="flex flex-col gap-1 border-t border-border p-3">
        <Tooltip content={collapsed ? "Expand sidebar" : null} side="right">
          <button type="button"
            onClick={onToggle}
            aria-label={collapsed ? "Expand sidebar" : "Collapse sidebar"}
            aria-expanded={!collapsed}
            className={cn(
              "flex h-8 items-center gap-2.5 rounded-md px-2.5 text-[13px] text-muted-foreground transition-colors hover:bg-surface-sunken hover:text-foreground",
              collapsed && "justify-center px-0",
            )}
          >
            {collapsed ? <PanelLeftOpen className="size-4" /> : <PanelLeftClose className="size-4" />}
            {!collapsed && "Collapse"}
          </button>
        </Tooltip>
        <UserMenu collapsed={collapsed} />
      </div>
    </aside>
  );
}
