import { lazy, Suspense, type ComponentType } from "react";
import { createBrowserRouter, Navigate } from "react-router";
import { AppShell } from "@/components/layout/app-shell";
import type { RouteHandle } from "@/components/layout/topbar";
import { RequireAuth, RequireCapability, SplashScreen } from "@/features/auth/guards";
import { PageContainer } from "@/components/shared/page-header";
import { Skeleton } from "@/components/ui/skeleton";
import { shortId } from "@/lib/utils";
import { NotFound, RouteError } from "./route-pages";

// Pages load on demand so the first paint ships only the shell.
function page<T extends Record<string, ComponentType>>(load: () => Promise<T>, name: keyof T, bare = false) {
  const Component = lazy(async () => ({ default: (await load())[name] as ComponentType }));
  return (
    <Suspense
      fallback={
        bare ? (
          <SplashScreen />
        ) : (
        <PageContainer>
          <Skeleton className="h-7 w-48" />
          <Skeleton className="mt-2 h-4 w-80" />
          <Skeleton className="mt-6 h-80 w-full rounded-xl" />
        </PageContainer>
        )
      }
    >
      <Component />
    </Suspense>
  );
}

const crumb = (value: RouteHandle["crumb"]): RouteHandle => ({ crumb: value });

export const router = createBrowserRouter([
  { path: "/login", element: page(() => import("@/features/auth/login-page"), "LoginPage", true) },
  { path: "/register", element: page(() => import("@/features/auth/register-page"), "RegisterPage", true) },
  {
    element: <RequireAuth />,
    errorElement: <RouteError />,
    children: [
      {
        element: <AppShell />,
        errorElement: <RouteError />,
        children: [
          { index: true, element: page(() => import("@/features/dashboard/dashboard-page"), "DashboardPage"), handle: crumb("Overview") },
          {
            path: "orders",
            handle: crumb("Orders"),
            children: [
              { index: true, element: page(() => import("@/features/orders/orders-page"), "OrdersPage") },
              { path: "new", element: page(() => import("@/features/orders/new-order-page"), "NewOrderPage"), handle: crumb("New order") },
              {
                path: ":id",
                element: page(() => import("@/features/orders/order-detail-page"), "OrderDetailPage"),
                handle: crumb((match) => `#${shortId(match.params.id ?? "")}`),
              },
            ],
          },
          {
            path: "products",
            handle: crumb("Products"),
            children: [
              { index: true, element: page(() => import("@/features/catalog/products-page"), "ProductsPage") },
              { path: ":id", element: page(() => import("@/features/catalog/product-detail-page"), "ProductDetailPage"), handle: crumb("Details") },
            ],
          },
          {
            path: "inventory",
            handle: crumb("Inventory"),
            element: <RequireCapability capability="inventory.manage">{page(() => import("@/features/inventory/inventory-page"), "InventoryPage")}</RequireCapability>,
          },
          {
            path: "access",
            handle: crumb("Access & roles"),
            element: <RequireCapability capability="access.manage">{page(() => import("@/features/access/access-page"), "AccessPage")}</RequireCapability>,
          },
          { path: "account", element: page(() => import("@/features/account/account-page"), "AccountPage"), handle: crumb("Account") },
          { path: "dashboard", element: <Navigate to="/" replace /> },
          { path: "*", element: <NotFound />, handle: crumb("Not found") },
        ],
      },
    ],
  },
]);
