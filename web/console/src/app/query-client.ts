import { MutationCache, QueryCache, QueryClient } from "@tanstack/react-query";
import { isApiError } from "@/services/api/errors";

// The gateway allows 100 requests per minute per user, so data stays fresh for 30 s and 4xx errors are never
// retried: they won't succeed unchanged. Transient failures (network, timeout, 5xx) get two backed-off retries.
export function createQueryClient() {
  return new QueryClient({
    queryCache: new QueryCache(),
    mutationCache: new MutationCache(),
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        gcTime: 5 * 60_000,
        refetchOnWindowFocus: true,
        retry: (failureCount, error) => failureCount < 2 && (!isApiError(error) || error.isTransient),
        retryDelay: (attempt) => Math.min(1000 * 2 ** attempt, 8000),
      },
      mutations: { retry: false },
    },
  });
}
