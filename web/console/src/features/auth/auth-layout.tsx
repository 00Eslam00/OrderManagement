import { Activity, PackageCheck, ShieldCheck } from "lucide-react";
import type { ReactNode } from "react";
import { LogoMark } from "@/components/layout/logo";

const POINTS = [
  { icon: Activity, title: "Live order status", text: "Every step from stock reservation to delivery, pushed the moment it happens." },
  { icon: PackageCheck, title: "Catalog and stock", text: "Products, prices and on-hand inventory in one place." },
  { icon: ShieldCheck, title: "Role-based access", text: "Customers see their own orders; support and admins see everything." },
];

export function AuthLayout({ title, description, children, footer }: { title: string; description: string; children: ReactNode; footer?: ReactNode }) {
  return (
    <div className="grid min-h-dvh lg:grid-cols-[1fr_minmax(0,560px)] xl:grid-cols-[1fr_minmax(0,640px)]">
      <main className="flex flex-col px-6 py-8 sm:px-10">
        <div className="flex items-center gap-2.5">
          <LogoMark />
          <span className="text-[14px] font-semibold tracking-[-0.01em]">OMS Console</span>
        </div>
        <div className="mx-auto flex w-full max-w-sm flex-1 flex-col justify-center py-10 page-enter">
          <h1 className="text-2xl font-semibold tracking-[-0.02em]">{title}</h1>
          <p className="mt-1.5 text-[13px] text-muted-foreground">{description}</p>
          <div className="mt-8">{children}</div>
          {footer && <div className="mt-6 text-center text-[13px] text-muted-foreground">{footer}</div>}
        </div>
        <p className="text-xs text-subtle-foreground">Order Management System</p>
      </main>

      <aside className="relative hidden overflow-hidden bg-[#0e1020] lg:block" aria-hidden>
        <div className="absolute inset-0 bg-[radial-gradient(ellipse_80%_60%_at_70%_20%,rgba(99,102,241,0.35),transparent_60%)]" />
        <div className="absolute inset-0 bg-[linear-gradient(to_right,rgba(255,255,255,0.04)_1px,transparent_1px),linear-gradient(to_bottom,rgba(255,255,255,0.04)_1px,transparent_1px)] bg-[size:48px_48px] [mask-image:radial-gradient(ellipse_at_center,black_40%,transparent_75%)]" />
        <div className="relative flex h-full flex-col justify-end p-12 text-white">
          <div className="mb-10 max-w-md rounded-xl border border-white/10 bg-white/[0.04] p-5 backdrop-blur-sm">
            <div className="flex items-center justify-between text-xs text-white/60">
              <span className="font-mono">Order 01a2a363</span>
              <span className="inline-flex items-center gap-1.5 rounded-full bg-emerald-400/15 px-2 py-0.5 font-medium text-emerald-300">
                <span className="size-1.5 rounded-full bg-emerald-400" /> Live
              </span>
            </div>
            <div className="mt-4 flex items-center gap-1.5">
              {["Placed", "Reserved", "Paid", "Shipped", "Delivered"].map((step, index) => (
                <div key={step} className="flex-1">
                  <div className={index < 4 ? "h-1 rounded-full bg-indigo-400" : "h-1 rounded-full bg-white/15"} />
                  <p className="mt-2 text-[11px] text-white/55">{step}</p>
                </div>
              ))}
            </div>
          </div>
          <h2 className="max-w-md text-[28px] leading-9 font-semibold tracking-[-0.02em]">Run orders from placement to the doorstep.</h2>
          <ul className="mt-8 grid max-w-md gap-5">
            {POINTS.map((point) => (
              <li key={point.title} className="flex gap-3.5">
                <span className="flex size-8 shrink-0 items-center justify-center rounded-lg border border-white/10 bg-white/5">
                  <point.icon className="size-4 text-indigo-300" />
                </span>
                <span>
                  <span className="block text-sm font-medium">{point.title}</span>
                  <span className="mt-0.5 block text-[13px] text-white/60">{point.text}</span>
                </span>
              </li>
            ))}
          </ul>
        </div>
      </aside>
    </div>
  );
}
