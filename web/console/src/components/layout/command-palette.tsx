import * as DialogPrimitive from "@radix-ui/react-dialog";
import { useQuery } from "@tanstack/react-query";
import { ArrowRight, CornerDownLeft, Hash, Loader2, Package, Search, UserRound, type LucideIcon } from "lucide-react";
import { useEffect, useMemo, useState } from "react";
import { useNavigate } from "react-router";
import { overlayClass } from "@/components/ui/dialog";
import { navigationFor } from "@/config/navigation";
import { can } from "@/features/auth/permissions";
import { useCurrentUser } from "@/features/auth/use-session";
import { formatMoney } from "@/lib/format";
import { cn, isGuid } from "@/lib/utils";
import { catalogService } from "@/services/catalog.service";

interface Command {
  id: string;
  group: string;
  label: string;
  hint?: string;
  icon: LucideIcon;
  run: () => void;
}

/**
 * Global search (⌘K / Ctrl+K). The backend has no cross-entity search, so this offers exactly what it supports:
 * open an order (or a customer's orders, for staff) by id, search the catalog by name or SKU, and jump to a page.
 */
export function CommandPalette({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const navigate = useNavigate();
  const user = useCurrentUser();
  const [term, setTerm] = useState("");
  const [debounced, setDebounced] = useState("");
  const [active, setActive] = useState(0);
  const trimmed = term.trim();
  const guid = isGuid(trimmed);

  useEffect(() => {
    const timer = setTimeout(() => setDebounced(trimmed), 250);
    return () => clearTimeout(timer);
  }, [trimmed]);

  const products = useQuery({
    queryKey: ["products", "palette", debounced],
    queryFn: ({ signal }) => catalogService.list({ search: debounced, page: 1, pageSize: 6 }, signal),
    enabled: open && debounced.length >= 2 && !isGuid(debounced),
    staleTime: 60_000,
  });

  const go = (to: string) => () => {
    setTerm("");
    onOpenChange(false);
    navigate(to);
  };

  const commands = useMemo<Command[]>(() => {
    const list: Command[] = [];
    if (guid) {
      const id = trimmed.toLowerCase();
      list.push({ id: "order", group: "Go to", label: "Open order", hint: id, icon: Hash, run: go(`/orders/${id}`) });
      if (can(user, "orders.viewAny")) {
        list.push({ id: "customer", group: "Go to", label: "Orders from customer", hint: id, icon: UserRound, run: go(`/orders?customer=${id}`) });
      }
      list.push({ id: "product", group: "Go to", label: "Open product", hint: id, icon: Package, run: go(`/products/${id}`) });
    } else {
      for (const product of products.data?.items ?? []) {
        list.push({
          id: `p-${product.id}`,
          group: "Products",
          label: product.name,
          hint: `${product.sku} · ${formatMoney(product.price, product.currency)}`,
          icon: Package,
          run: go(`/products/${product.id}`),
        });
      }
      const q = trimmed.toLowerCase();
      for (const section of navigationFor(user)) {
        for (const item of section.items) {
          if (!q || item.label.toLowerCase().includes(q)) {
            list.push({ id: `n-${item.to}`, group: "Pages", label: item.label, icon: item.icon, run: go(item.to) });
          }
        }
      }
      if (!q || "new order".includes(q)) {
        list.push({ id: "new-order", group: "Actions", label: "New order", icon: ArrowRight, run: go("/orders/new") });
      }
    }
    return list;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [guid, trimmed, products.data, user]);

  const activeIndex = Math.min(active, Math.max(commands.length - 1, 0));

  const groups = commands.reduce<Record<string, Command[]>>((acc, command) => {
    (acc[command.group] ??= []).push(command);
    return acc;
  }, {});

  return (
    <DialogPrimitive.Root
      open={open}
      onOpenChange={(next) => {
        if (!next) setTerm("");
        onOpenChange(next);
      }}
    >
      <DialogPrimitive.Portal>
        <DialogPrimitive.Overlay className={overlayClass} />
        <DialogPrimitive.Content
          className="fixed top-[12vh] left-1/2 z-50 w-[calc(100vw-2rem)] max-w-xl -translate-x-1/2 overflow-hidden rounded-xl border border-border bg-surface shadow-pop outline-none data-[state=open]:animate-in data-[state=open]:fade-in-0 data-[state=open]:zoom-in-[0.98]"
          onKeyDown={(event) => {
            if (event.key === "ArrowDown") {
              event.preventDefault();
              setActive(Math.min(activeIndex + 1, commands.length - 1));
            } else if (event.key === "ArrowUp") {
              event.preventDefault();
              setActive(Math.max(activeIndex - 1, 0));
            } else if (event.key === "Enter") {
              event.preventDefault();
              commands[activeIndex]?.run();
            }
          }}
        >
          <DialogPrimitive.Title className="sr-only">Search</DialogPrimitive.Title>
          <DialogPrimitive.Description className="sr-only">Search products, open an order by id, or jump to a page.</DialogPrimitive.Description>
          <div className="flex items-center gap-3 border-b border-border px-4">
            <Search className="size-4 shrink-0 text-subtle-foreground" aria-hidden />
            <input
              autoFocus
              value={term}
              onChange={(event) => {
                setTerm(event.target.value);
                setActive(0);
              }}
              placeholder="Search products, paste an order or customer ID…"
              className="h-12 flex-1 bg-transparent text-sm text-foreground outline-none placeholder:text-subtle-foreground"
              role="combobox"
              aria-expanded
              aria-controls="command-results"
              aria-activedescendant={commands[activeIndex] ? `cmd-${commands[activeIndex].id}` : undefined}
              maxLength={100}
            />
            {products.isFetching && <Loader2 className="size-4 animate-spin text-subtle-foreground" aria-label="Searching" />}
          </div>
          <div id="command-results" role="listbox" className="max-h-[50vh] overflow-y-auto p-2">
            {commands.length === 0 ? (
              <p className="px-3 py-8 text-center text-[13px] text-muted-foreground">
                {debounced.length >= 2 && !products.isFetching ? "No products match. Try a name or an exact SKU." : "Type to search."}
              </p>
            ) : (
              Object.entries(groups).map(([group, items]) => (
                <div key={group} className="mb-1 last:mb-0">
                  <p className="px-2.5 pt-2 pb-1 text-[11px] font-medium tracking-[0.04em] text-subtle-foreground uppercase">{group}</p>
                  {items.map((command) => {
                    const index = commands.indexOf(command);
                    return (
                      <div
                        key={command.id}
                        id={`cmd-${command.id}`}
                        role="option"
                        aria-selected={index === activeIndex}
                        onMouseMove={() => setActive(index)}
                        onClick={command.run}
                        className={cn(
                          "flex cursor-pointer items-center gap-3 rounded-lg px-2.5 py-2 text-[13px]",
                          index === activeIndex ? "bg-surface-sunken" : "",
                        )}
                      >
                        <command.icon className="size-4 shrink-0 text-muted-foreground" aria-hidden />
                        <span className="truncate font-medium text-foreground">{command.label}</span>
                        {command.hint && <span className="truncate font-mono text-xs text-muted-foreground">{command.hint}</span>}
                        {index === activeIndex && <CornerDownLeft className="ms-auto size-3.5 shrink-0 text-subtle-foreground" aria-hidden />}
                      </div>
                    );
                  })}
                </div>
              ))
            )}
          </div>
          <div className="flex items-center gap-4 border-t border-border bg-surface-muted px-4 py-2 text-[11px] text-muted-foreground">
            <span><kbd className="font-sans">↑↓</kbd> to navigate</span>
            <span><kbd className="font-sans">↵</kbd> to open</span>
            <span><kbd className="font-sans">esc</kbd> to close</span>
          </div>
        </DialogPrimitive.Content>
      </DialogPrimitive.Portal>
    </DialogPrimitive.Root>
  );
}
