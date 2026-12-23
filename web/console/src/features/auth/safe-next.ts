/** Only same-app paths: never follow ?next= to another origin ("//evil.example" or "https://…"). */
export function safeNext(next: string | null): string {
  return next && next.startsWith("/") && !next.startsWith("//") && !next.startsWith("/\\") ? next : "/";
}
