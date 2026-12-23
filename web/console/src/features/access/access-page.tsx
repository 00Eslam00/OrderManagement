import { useMutation } from "@tanstack/react-query";
import { Info, ShieldCheck, UserRound } from "lucide-react";
import { useState } from "react";
import { useSearchParams } from "react-router";
import { toast } from "sonner";
import { FormField } from "@/components/shared/form-field";
import { PageContainer, PageHeader } from "@/components/shared/page-header";
import { FormError } from "@/components/shared/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { cn, isGuid } from "@/lib/utils";
import { isApiError } from "@/services/api/errors";
import { usersService } from "@/services/auth.service";
import { ROLES, type Role } from "@/types/api";

const ROLE_INFO: Record<Role, { title: string; text: string }> = {
  customer: { title: "Customer", text: "Places orders and sees, tracks and cancels only their own." },
  support: { title: "Support", text: "Sees and cancels every customer's orders, payments and shipments." },
  admin: { title: "Administrator", text: "Everything support can do, plus the catalog, stock and roles." },
};

/**
 * Grant a role (POST /api/v1/users/{id}/roles, admin only). Identity has no user list, role listing or role removal,
 * so this is the one operation offered. User ids appear on every order as the customer id.
 */
export function AccessPage() {
  const [params] = useSearchParams();
  const [userId, setUserId] = useState(params.get("user") ?? "");
  const [role, setRole] = useState<Role>("support");
  const [idError, setIdError] = useState<string | null>(null);

  const assign = useMutation({
    mutationFn: ({ id, role }: { id: string; role: Role }) => usersService.assignRole(id, role),
    onSuccess: (_, { role }) => {
      toast.success(`Granted ${ROLE_INFO[role].title.toLowerCase()} role`, {
        description: "It takes effect when the user next signs in or their session refreshes (within 15 minutes).",
      });
    },
    onError: (error) => {
      if (isApiError(error) && error.code === "Identity.UserNotFound") setIdError("No user has this ID.");
    },
  });

  const submit = (event: React.FormEvent) => {
    event.preventDefault();
    if (!isGuid(userId)) return setIdError("Enter a full user ID (a GUID).");
    assign.mutate({ id: userId.trim().toLowerCase(), role });
  };

  return (
    <PageContainer width="narrow">
      <PageHeader title="Access & roles" description="Grant roles to user accounts. Roles add to what a user can do; they can't be removed here." />

      <Card>
        <CardHeader title="Grant a role" icon={<ShieldCheck />} />
        <form onSubmit={submit} noValidate>
          <CardBody className="flex flex-col gap-5">
            {assign.error && !(isApiError(assign.error) && assign.error.code === "Identity.UserNotFound") ? <FormError error={assign.error} /> : null}
            <FormField label="User ID" error={idError ?? undefined} hint="A customer's ID is shown on each of their orders.">
              <div className="relative">
                <UserRound className="pointer-events-none absolute start-3 top-1/2 size-4 -translate-y-1/2 text-subtle-foreground" aria-hidden />
                <Input
                  value={userId}
                  onChange={(event) => {
                    setUserId(event.target.value);
                    setIdError(null);
                  }}
                  aria-invalid={idError ? true : undefined}
                  className="ps-9 font-mono text-[12.5px]"
                  placeholder="00000000-0000-0000-0000-000000000000"
                />
              </div>
            </FormField>

            <fieldset>
              <legend className="mb-2 text-[13px] font-medium">Role</legend>
              <div className="grid gap-2 sm:grid-cols-3" role="radiogroup">
                {ROLES.map((value) => (
                  <label
                    key={value}
                    className={cn(
                      "flex cursor-pointer flex-col gap-1 rounded-lg border p-3 transition-colors has-[:focus-visible]:outline-2 has-[:focus-visible]:outline-ring",
                      role === value ? "border-primary bg-primary-soft/50" : "border-border hover:border-border-strong",
                    )}
                  >
                    <input type="radio" name="role" value={value} checked={role === value} onChange={() => setRole(value)} className="sr-only" />
                    <span className="flex items-center justify-between text-[13px] font-medium">
                      {ROLE_INFO[value].title}
                      {role === value && <span className="size-2 rounded-full bg-primary" aria-hidden />}
                    </span>
                    <span className="text-xs text-muted-foreground">{ROLE_INFO[value].text}</span>
                  </label>
                ))}
              </div>
            </fieldset>

            <div className="flex items-start gap-2.5 rounded-lg bg-surface-sunken px-3 py-2.5 text-xs text-muted-foreground">
              <Info className="mt-px size-3.5 shrink-0" aria-hidden />
              New roles take effect at the user's next sign-in or session refresh.
            </div>
          </CardBody>
          <div className="flex justify-end border-t border-border px-5 py-3.5">
            <Button type="submit" variant="primary" loading={assign.isPending}>
              Grant <Badge tone="primary" className="border-white/20 bg-white/15 text-white">{ROLE_INFO[role].title}</Badge>
            </Button>
          </div>
        </form>
      </Card>
    </PageContainer>
  );
}
