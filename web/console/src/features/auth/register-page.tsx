import { zodResolver } from "@hookform/resolvers/zod";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { Link, Navigate, useNavigate } from "react-router";
import { z } from "zod";
import { FormError } from "@/components/shared/states";
import { FormField } from "@/components/shared/form-field";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { isApiError } from "@/services/api/errors";
import { authService } from "@/services/auth.service";
import { AuthLayout } from "./auth-layout";
import { signIn } from "./session";
import { useSession } from "./use-session";

// ASP.NET Core Identity's default password rules, so most mistakes are caught before the round trip.
const schema = z.object({
  fullName: z.string().trim().min(1, "Enter your full name.").max(100, "At most 100 characters."),
  email: z.string().trim().min(1, "Enter your email.").email("Enter a valid email address."),
  password: z
    .string()
    .min(8, "At least 8 characters.")
    .regex(/[a-z]/, "Include a lowercase letter.")
    .regex(/[A-Z]/, "Include an uppercase letter.")
    .regex(/\d/, "Include a digit.")
    .regex(/[^a-zA-Z0-9]/, "Include a symbol."),
});

type Values = z.infer<typeof schema>;

export function RegisterPage() {
  const { status } = useSession();
  const navigate = useNavigate();
  const [error, setError] = useState<unknown>(null);
  const form = useForm<Values>({ resolver: zodResolver(schema), defaultValues: { fullName: "", email: "", password: "" } });

  if (status === "authenticated") return <Navigate to="/" replace />;

  const onSubmit = form.handleSubmit(async (values) => {
    setError(null);
    try {
      await authService.register(values.email, values.password, values.fullName);
    } catch (e) {
      // Identity reports field errors as "Email" / "Password" / "FullName".
      if (isApiError(e) && e.isValidation) {
        for (const [field, messages] of Object.entries(e.fieldErrors)) {
          const name = (field.charAt(0).toLowerCase() + field.slice(1)) as keyof Values;
          if (name in values) form.setError(name, { message: messages.join(" ") });
        }
      } else if (isApiError(e) && e.code === "Identity.DuplicateEmail") {
        form.setError("email", { message: e.message });
      } else {
        setError(e);
      }
      return;
    }
    try {
      await signIn(values.email, values.password);
      navigate("/", { replace: true });
    } catch {
      navigate(`/login?registered=1&email=${encodeURIComponent(values.email)}`, { replace: true });
    }
  });

  return (
    <AuthLayout
      title="Create your account"
      description="Place orders and follow them live to your door."
      footer={
        <>
          Already have an account?{" "}
          <Link to="/login" className="font-medium text-primary hover:underline">
            Sign in
          </Link>
        </>
      }
    >
      <form onSubmit={onSubmit} noValidate className="flex flex-col gap-4">
        <FormError error={error} />
        <FormField label="Full name" error={form.formState.errors.fullName?.message}>
          <Input autoComplete="name" autoFocus {...form.register("fullName")} />
        </FormField>
        <FormField label="Email" error={form.formState.errors.email?.message}>
          <Input type="email" autoComplete="email" {...form.register("email")} />
        </FormField>
        <FormField
          label="Password"
          error={form.formState.errors.password?.message}
          hint="8+ characters with upper and lower case letters, a digit and a symbol."
        >
          <Input type="password" autoComplete="new-password" {...form.register("password")} />
        </FormField>
        <Button type="submit" variant="primary" size="lg" className="mt-2" loading={form.formState.isSubmitting}>
          Create account
        </Button>
      </form>
    </AuthLayout>
  );
}
