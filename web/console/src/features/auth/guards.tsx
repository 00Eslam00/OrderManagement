import { ShieldAlert } from "lucide-react";
import type { ReactNode } from "react";
import { Link, Navigate, Outlet, useLocation } from "react-router";
import { PageContainer } from "@/components/shared/page-header";
import { EmptyState } from "@/components/shared/states";
import { Button } from "@/components/ui/button";
import { LogoMark } from "@/components/layout/logo";
import { can, type Capability } from "./permissions";
import { useSession } from "./use-session";

export function SplashScreen() {
  return (
    <div className="flex min-h-dvh items-center justify-center" role="status" aria-label="Loading">
      <LogoMark className="size-9 animate-pulse" />
    </div>
  );
}

/** Signed-in routes. Unauthenticated visitors go to sign-in and come back afterwards. */
export function RequireAuth() {
  const { status } = useSession();
  const location = useLocation();

  if (status === "initializing") return <SplashScreen />;
  if (status === "anonymous") {
    const next = location.pathname + location.search;
    return <Navigate to={next === "/" ? "/login" : `/login?next=${encodeURIComponent(next)}`} replace />;
  }
  return <Outlet />;
}

/** Routes for one capability. The server enforces it anyway; this avoids showing a page of 403s. */
export function RequireCapability({ capability, children }: { capability: Capability; children: ReactNode }) {
  const { user } = useSession();
  if (can(user, capability)) return <>{children}</>;
  return (
    <PageContainer>
      <EmptyState
        icon={ShieldAlert}
        title="You don't have access to this page"
        description="It needs a role your account doesn't have. Ask an administrator if you need it."
        action={
          <Button asChild>
            <Link to="/">Back to overview</Link>
          </Button>
        }
      />
    </PageContainer>
  );
}
