import { ChevronsUpDown, LogOut, Monitor, Moon, Sun, UserRound } from "lucide-react";
import { useNavigate } from "react-router";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { primaryRoleLabel } from "@/features/auth/permissions";
import { signOut } from "@/features/auth/session";
import { useCurrentUser } from "@/features/auth/use-session";
import { useTheme } from "@/lib/theme";
import { cn, initials } from "@/lib/utils";

export function Avatar({ name, className }: { name: string; className?: string }) {
  return (
    <span
      className={cn(
        "flex size-8 shrink-0 items-center justify-center rounded-full bg-gradient-to-br from-primary/90 to-violet-500 text-[11px] font-semibold text-white",
        className,
      )}
      aria-hidden
    >
      {initials(name)}
    </span>
  );
}

export function UserMenu({ collapsed, placement = "sidebar" }: { collapsed?: boolean; placement?: "sidebar" | "topbar" }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const { preference, setTheme } = useTheme();

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        {placement === "topbar" ? (
          <button type="button" className="rounded-full focus-visible:outline-2" aria-label="Account menu">
            <Avatar name={user.fullName} />
          </button>
        ) : (
          <button type="button"
            className={cn(
              "flex w-full items-center gap-2.5 rounded-lg p-1.5 text-start transition-colors hover:bg-surface-sunken",
              collapsed && "justify-center",
            )}
            aria-label="Account menu"
          >
            <Avatar name={user.fullName} />
            {!collapsed && (
              <>
                <span className="min-w-0 flex-1">
                  <span className="block truncate text-[13px] font-medium text-foreground">{user.fullName}</span>
                  <span className="block truncate text-xs text-muted-foreground">{primaryRoleLabel(user)}</span>
                </span>
                <ChevronsUpDown className="size-4 text-subtle-foreground" />
              </>
            )}
          </button>
        )}
      </DropdownMenuTrigger>
      <DropdownMenuContent align={placement === "topbar" ? "end" : "start"} side={placement === "topbar" ? "bottom" : "top"} className="w-60">
        <DropdownMenuLabel className="font-normal">
          <span className="block truncate text-[13px] font-medium text-foreground">{user.fullName}</span>
          <span className="block truncate">{user.email}</span>
        </DropdownMenuLabel>
        <DropdownMenuSeparator />
        <DropdownMenuItem onSelect={() => navigate("/account")}>
          <UserRound /> Account & preferences
        </DropdownMenuItem>
        <DropdownMenuSeparator />
        <DropdownMenuLabel>Theme</DropdownMenuLabel>
        {(
          [
            ["light", "Light", Sun],
            ["dark", "Dark", Moon],
            ["system", "System", Monitor],
          ] as const
        ).map(([value, label, Icon]) => (
          <DropdownMenuItem key={value} onSelect={(event) => { event.preventDefault(); setTheme(value); }}>
            <Icon /> {label}
            {preference === value && <span className="ms-auto size-1.5 rounded-full bg-primary" aria-label="selected" />}
          </DropdownMenuItem>
        ))}
        <DropdownMenuSeparator />
        <DropdownMenuItem
          destructive
          onSelect={() => {
            void signOut().then(() => navigate("/login", { replace: true }));
          }}
        >
          <LogOut /> Sign out
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
