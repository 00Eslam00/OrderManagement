# syntax=docker/dockerfile:1
# One image recipe for every .NET service (ADR-0017). Build from the repository root:
#   docker build -f deploy/docker/service.Dockerfile --build-arg PROJECT=src/Services/Catalog/Catalog.Api -t oms/catalog .
# The runtime image is Ubuntu "chiseled": no shell, no package manager, non-root (uid 1654). "extra" adds ICU and
# tzdata, which SQL Server culture handling and time zones need.
ARG DOTNET_VERSION=9.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG PROJECT
WORKDIR /src
# Build settings first, then sources. NuGet packages live in a BuildKit cache (locked: parallel builds share it),
# so a code change doesn't re-download them.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
RUN --mount=type=cache,id=oms-nuget,target=/root/.nuget/packages,sharing=locked \
    test -n "${PROJECT}" || { echo "--build-arg PROJECT is required" >&2; exit 1; }; \
    dotnet restore "${PROJECT}"
RUN --mount=type=cache,id=oms-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish "${PROJECT}" -c Release --no-restore -o /app \
    # One entrypoint name for every service: the app host finds its own assembly, whatever the file is called.
    && mv "/app/$(basename "${PROJECT}")" /app/oms-service

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled-extra AS runtime
ARG VERSION=dev
ARG REVISION=unknown
LABEL org.opencontainers.image.title="oms-service" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}" \
      org.opencontainers.image.licenses="MIT"
WORKDIR /app
# Owned by root and read-only to the app user: a compromised process can't rewrite its own binaries.
COPY --from=build --chown=0:0 --chmod=0755 /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0 \
    DOTNET_GCHeapHardLimitPercent=0x4B \
    OTEL_SERVICE_VERSION=${VERSION}
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["/app/oms-service"]
