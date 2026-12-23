import { QueryClientProvider } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { Toaster } from "sonner";
import { TooltipProvider } from "@/components/ui/tooltip";
import { session } from "@/features/auth/session";
import { useTheme } from "@/lib/theme";
import { createQueryClient } from "./query-client";

export function Providers({ children }: { children: ReactNode }) {
  const [queryClient] = useState(createQueryClient);
  const { resolved } = useTheme();

  // Another user may sign in next on this tab: never show them cached data from the previous session.
  useEffect(() => session.onEnd(() => queryClient.clear()), [queryClient]);

  return (
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={300} skipDelayDuration={100}>
        {children}
        <Toaster
          theme={resolved}
          position="bottom-right"
          closeButton
          toastOptions={{ classNames: { toast: "!rounded-xl !border-border !shadow-pop !font-sans", description: "!text-muted-foreground" } }}
        />
      </TooltipProvider>
    </QueryClientProvider>
  );
}
