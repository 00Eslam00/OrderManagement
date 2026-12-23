import { Compass } from "lucide-react";
import { Link, useRouteError } from "react-router";
import { PageContainer } from "@/components/shared/page-header";
import { EmptyState, ErrorState } from "@/components/shared/states";
import { Button } from "@/components/ui/button";

export function NotFound() {
  return (
    <PageContainer>
      <EmptyState
        icon={Compass}
        title="Page not found"
        description="The link may be broken, or the page may have moved."
        action={
          <Button asChild>
            <Link to="/">Back to overview</Link>
          </Button>
        }
      />
    </PageContainer>
  );
}

export function RouteError() {
  const error = useRouteError();
  return (
    <PageContainer>
      <ErrorState error={error} title="Something went wrong on this page" onRetry={() => window.location.reload()} />
    </PageContainer>
  );
}

