namespace Deploy.Tests;

/// <summary>The container images' build recipes (deploy/docker, ADR-0017).</summary>
public sealed class ImageTests
{
    [Fact]
    public void Service_images_are_chiseled_and_run_as_the_non_root_app_user()
    {
        var dockerfile = Repo.Read("deploy", "docker", "service.Dockerfile");
        var runtime = dockerfile[dockerfile.LastIndexOf("FROM ", StringComparison.Ordinal)..];

        runtime.ShouldContain("-noble-chiseled-extra");
        runtime.ShouldContain("USER $APP_UID");
        runtime.ShouldContain("--chown=0:0", customMessage: "binaries are not writable by the app user");
    }

    [Fact]
    public void The_ui_image_runs_unprivileged_nginx()
    {
        var dockerfile = Repo.Read("deploy", "docker", "web.Dockerfile");

        dockerfile.ShouldContain("FROM nginxinc/nginx-unprivileged:");
        dockerfile.ShouldContain("USER 101");
    }

    [Fact]
    public void Development_secrets_never_reach_the_build_context()
    {
        var ignored = File.ReadAllLines(Repo.PathOf(".dockerignore"));

        ignored.ShouldContain("**/appsettings.Development.json");
        ignored.ShouldContain("**/keys/");
        ignored.ShouldContain("**/.env");
    }
}
