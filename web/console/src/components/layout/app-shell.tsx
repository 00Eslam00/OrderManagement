import { useEffect, useState } from "react";
import { Outlet } from "react-router";
import { Dialog, SheetContent } from "@/components/ui/dialog";
import { useLocalStorage } from "@/lib/use-local-storage";
import { CommandPalette } from "./command-palette";
import { Logo } from "./logo";
import { Sidebar, SidebarNav } from "./sidebar";
import { Topbar } from "./topbar";
import { UserMenu } from "./user-menu";

export function AppShell() {
  const [collapsed, setCollapsed] = useLocalStorage("oms.sidebar.collapsed", false);
  const [mobileOpen, setMobileOpen] = useState(false);
  const [searchOpen, setSearchOpen] = useState(false);
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "k") {
        event.preventDefault();
        setSearchOpen((open) => !open);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  return (
    <div className="flex min-h-dvh">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:fixed focus:top-3 focus:left-3 focus:z-[60] focus:rounded-md focus:bg-surface focus:px-3 focus:py-2 focus:shadow-pop"
      >
        Skip to content
      </a>
      <Sidebar collapsed={collapsed} onToggle={() => setCollapsed(!collapsed)} />

      <Dialog open={mobileOpen} onOpenChange={setMobileOpen}>
        <SheetContent title="Navigation">
          <div className="flex h-14 items-center border-b border-border px-4">
            <Logo />
          </div>
          <SidebarNav onNavigate={() => setMobileOpen(false)} />
          <div className="border-t border-border p-3">
            <UserMenu />
          </div>
        </SheetContent>
      </Dialog>

      <div className="flex min-w-0 flex-1 flex-col">
        <Topbar onOpenMenu={() => setMobileOpen(true)} onOpenSearch={() => setSearchOpen(true)} />
        <main id="main" className="flex-1" tabIndex={-1}>
          <Outlet />
        </main>
      </div>
      <CommandPalette open={searchOpen} onOpenChange={setSearchOpen} />
    </div>
  );
}
