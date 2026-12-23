# syntax=docker/dockerfile:1
# The OMS Console (web/console): a static Vite build served by unprivileged nginx (uid 101, port 8080), which also proxies /api
# and /hubs to the gateway, so the browser talks to one origin. Build from the repository root:
#   docker build -f deploy/docker/web.Dockerfile -t oms/web .
FROM node:22-alpine AS build
WORKDIR /ui
COPY web/console/package.json web/console/package-lock.json ./
RUN --mount=type=cache,id=oms-npm,target=/root/.npm npm ci --no-audit --no-fund
COPY web/console/ ./
RUN npm run lint && npm test && npm run build

FROM nginxinc/nginx-unprivileged:1.29-alpine AS runtime
# The base image is rebuilt less often than Alpine ships security fixes (the Trivy gate in delivery.yml caught a
# critical brotli-libs one), so take them now, as root, then drop back to nginx's unprivileged user below.
USER root
RUN apk upgrade --no-cache
ARG VERSION=dev
LABEL org.opencontainers.image.title="oms-web" org.opencontainers.image.version="${VERSION}"
COPY deploy/docker/web/nginx.conf /etc/nginx/conf.d/default.conf
COPY deploy/docker/web/security-headers.conf /etc/nginx/snippets/security-headers.conf
COPY --from=build /ui/dist /usr/share/nginx/html
EXPOSE 8080
USER 101
