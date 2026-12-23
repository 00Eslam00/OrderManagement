import { zodResolver } from "@hookform/resolvers/zod";
import { Info } from "lucide-react";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { Link, Navigate, useNavigate, useSearchParams } from "react-router";
import { z } from "zod";
import { FormError } from "@/components/shared/states";
import { FormField } from "@/components/shared/form-field";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { AuthLayout } from "./auth-layout";
import { safeNext } from "./safe-next";
import { signIn } from "./session";
import { useSession } from "./use-session";

const schema = z.object({
  email: z.string().trim().min(1, "Enter your email.").email("Enter a valid email address."),
  password: z.string().min(1, "Enter your password."),
});

type Values = z.infer<typeof schema>;

const ENDED = {
  expired: "Your session expired. Please sign in again.",
  revoked: "For your security, this session was signed out because its sign-in token was used elsewhere.",
  "signed-out": null,
} as const;

export function LoginPage() {
  const { status, endedBecause } = useSession();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const [error, setError] = useState<unknown>(null);
  const next = safeNext(params.get("next"));

  const form = useForm<Values>({ resolver: zodResolver(schema), defaultValues: { email: params.get("email") ?? "", password: "" } });

  if (status === "authenticated") return <Navigate to={next} replace />;

  const onSubmit = form.handleSubmit(async (values) => {
    setError(null);
    try {
      await signIn(values.email, values.password);
      navigate(next, { replace: true });
    } catch (e) {
      setError(e);
      form.resetField("password");
      form.setFocus("password");
    }
  });

  const notice = endedBecause ? ENDED[endedBecause] : params.get("registered") ? "Account created. Sign in to continue." : null;

  return (
    <AuthLayout
      title="Sign in"
      description="Welcome back. Sign in to manage and track orders."
      footer={
        <>
          New here?{" "}
          <Link to="/register" className="font-medium text-primary hover:underline">
            Create an account
          </Link>
        </>
      }
    >
      <form onSubmit={onSubmit} noValidate className="flex flex-col gap-4">
        {notice && (
          <div role="status" className="flex gap-2.5 rounded-lg border border-border bg-surface px-3 py-2.5 text-[13px] text-muted-foreground">
            <Info className="mt-0.5 size-4 shrink-0 text-primary" aria-hidden />
            {notice}
          </div>
        )}
        <FormError error={error} />
        <FormField label="Email" error={form.formState.errors.email?.message}>
          <Input type="email" autoComplete="username" autoFocus {...form.register("email")} />
        </FormField>
        <FormField label="Password" error={form.formState.errors.password?.message}>
          <Input type="password" autoComplete="current-password" {...form.register("password")} />
        </FormField>
        <Button type="submit" variant="primary" size="lg" className="mt-2" loading={form.formState.isSubmitting}>
          Sign in
        </Button>
        {import.meta.env.DEV && (
          <p className="text-center text-xs text-subtle-foreground">
            Development admin: <span className="font-mono">admin@oms.local</span>
          </p>
        )}
      </form>
    </AuthLayout>
  );
}
