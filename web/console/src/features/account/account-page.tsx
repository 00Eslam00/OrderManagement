import { KeyRound, LogOut, Palette, UserRound } from "lucide-react";
import { useNavigate } from "react-router";
import { IdText } from "@/components/shared/copy-button";
import { DetailList } from "@/components/shared/detail-list";
import { PageContainer, PageHeader } from "@/components/shared/page-header";
import { Avatar } from "@/components/layout/user-menu";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardBody, CardHeader } from "@/components/ui/card";
import { Segmented } from "@/components/ui/segmented";
import { primaryRoleLabel } from "@/features/auth/permissions";
import { signOut } from "@/features/auth/session";
import { useCurrentUser, useSession } from "@/features/auth/use-session";
import { formatTime } from "@/lib/format";
import { useTheme, type ThemePreference } from "@/lib/theme";

export function AccountPage() {
  const user = useCurrentUser();
  const { accessTokenExpiresAt } = useSession();
  const { preference, setTheme } = useTheme();
  const navigate = useNavigate();

  return (
    <PageContainer width="narrow">
      <PageHeader title="Account" description="Your profile, preferences and session." />

      <div className="flex flex-col gap-6">
        <Card>
          <CardHeader title="Profile" icon={<UserRound />} description="Managed by Identity. Name and email can't be changed here." />
          <CardBody className="flex flex-col gap-5">
            <div className="flex items-center gap-4">
              <Avatar name={user.fullName} className="size-12 text-sm" />
              <div className="min-w-0">
                <p className="truncate text-[15px] font-semibold">{user.fullName}</p>
                <p className="truncate text-[13px] text-muted-foreground">{user.email}</p>
              </div>
            </div>
            <DetailList
              items={[
                { label: "Access level", value: primaryRoleLabel(user) },
                {
                  label: "Roles",
                  value: (
                    <span className="flex flex-wrap gap-1.5">
                      {user.roles.map((role) => (
                        <Badge key={role} tone={role === "admin" ? "primary" : role === "support" ? "info" : "neutral"}>
                          {role}
                        </Badge>
                      ))}
                    </span>
                  ),
                },
                { label: "User ID", value: <IdText id={user.id} full /> },
              ]}
            />
          </CardBody>
        </Card>

        <Card>
          <CardHeader title="Appearance" icon={<Palette />} />
          <CardBody className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
            <div>
              <p className="text-[13px] font-medium">Theme</p>
              <p className="text-xs text-muted-foreground">System follows your device setting.</p>
            </div>
            <Segmented<ThemePreference>
              label="Theme"
              value={preference}
              onChange={setTheme}
              options={[
                { value: "light", label: "Light" },
                { value: "dark", label: "Dark" },
                { value: "system", label: "System" },
              ]}
            />
          </CardBody>
        </Card>

        <Card>
          <CardHeader title="Session" icon={<KeyRound />} />
          <CardBody className="flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between">
            <p className="text-[13px] text-muted-foreground">
              You stay signed in on this tab until you close it or sign out.
              {accessTokenExpiresAt && <> The session renews automatically (next around {formatTime(accessTokenExpiresAt)}).</>}
            </p>
            <Button
              variant="danger-ghost"
              className="shrink-0 border border-danger/25"
              onClick={() => void signOut().then(() => navigate("/login", { replace: true }))}
            >
              <LogOut /> Sign out
            </Button>
          </CardBody>
        </Card>
      </div>
    </PageContainer>
  );
}
