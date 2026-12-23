import { ChevronRight, Menu, Moon, Search, Sun } from "lucide-react";
import { Fragment } from "react";
import { Link, useMatches, type UIMatch } from "react-router";
import { Button } from "@/components/ui/button";
import { Tooltip } from "@/components/ui/tooltip";
import { LiveIndicator } from "@/features/orders/components/live-indicator";
import { useTheme } from "@/lib/theme";
import { UserMenu } from "./user-menu";

export interface RouteHandle {
  crumb?: string | ((match: UIMatch) => string);
}

function Breadcrumbs() {
  const matches = useMatches() as UIMatch<unknown, RouteHandle>[];
  const crumbs = matches
    .filter((match) => match.handle?.crumb)
    .map((match) => ({
      to: match.pathname,
      label: typeof match.handle.crumb === "function" ? match.handle.crumb(match) : match.handle.crumb!,
    }));

  return (
    <nav aria-label="Breadcrumb" className="min-w-0">
      <ol className="flex min-w-0 items-center gap-1.5 text-[13px]">
        {crumbs.map((crumb, index) => {
          const last = index === crumbs.length - 1;
          return (
            <Fragment key={crumb.to}>
              {index > 0 && <ChevronRight className="size-3.5 shrink-0 text-subtle-foreground" aria-hidden />}
              <li className="min-w-0 truncate">
                {last ? (
                  <span aria-current="page" className="font-medium text-foreground">{crumb.label}</span>
                ) : (
                  <Link to={crumb.to} className="text-muted-foreground transition-colors hover:text-foreground">{crumb.label}</Link>
                )}
              </li>
            </Fragment>
          );
        })}
      </ol>
    </nav>
  );
}

export function Topbar({ onOpenMenu, onOpenSearch }: { onOpenMenu: () => void; onOpenSearch: () => void }) {
  const { resolved, setTheme } = useTheme();
  const isMac = typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform);

  return (
    <header className="sticky top-0 z-30 flex h-14 items-center gap-3 border-b border-border bg-background/85 px-4 backdrop-blur-md sm:px-6 lg:px-8">
      <Button variant="ghost" size="icon-sm" className="-ms-1 lg:hidden" onClick={onOpenMenu} aria-label="Open navigation">
        <Menu />
      </Button>
      <div className="min-w-0 flex-1">
        <Breadcrumbs />
      </div>

      <button type="button"
        onClick={onOpenSearch}
        className="hidden h-8 w-64 items-center gap-2 rounded-md border border-border bg-surface px-2.5 text-[13px] text-subtle-foreground shadow-xs transition-colors hover:border-border-strong hover:text-muted-foreground md:flex"
      >
        <Search className="size-4" aria-hidden />
        <span className="flex-1 text-start">Search…</span>
        <kbd className="rounded border border-border bg-surface-sunken px-1.5 font-sans text-[11px] text-muted-foreground">{isMac ? "⌘" : "Ctrl"} K</kbd>
      </button>
      <Button variant="ghost" size="icon-sm" className="md:hidden" onClick={onOpenSearch} aria-label="Search">
        <Search />
      </Button>

      <LiveIndicator />

      <Tooltip content={resolved === "dark" ? "Light theme" : "Dark theme"}>
        <Button
          variant="ghost"
          size="icon-sm"
          onClick={() => setTheme(resolved === "dark" ? "light" : "dark")}
          aria-label={resolved === "dark" ? "Switch to light theme" : "Switch to dark theme"}
        >
          {resolved === "dark" ? <Sun /> : <Moon />}
        </Button>
      </Tooltip>
      <div className="lg:hidden">
        <UserMenu placement="topbar" />
      </div>
    </header>
  );
}
