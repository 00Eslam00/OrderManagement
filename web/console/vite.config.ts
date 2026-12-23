import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { fileURLToPath, URL } from "node:url";
import { defineConfig } from "vitest/config";

// Everything goes through the gateway, so the browser sees a single origin: no CORS, and the SignalR WebSocket is
// proxied like any other request. OMS_GATEWAY is a dev-server setting only; it never reaches the bundle.
const gateway = process.env.OMS_GATEWAY ?? "http://localhost:5100";

export default defineConfig({
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: { "@": fileURLToPath(new URL("./src", import.meta.url)) },
  },
  server: {
    port: Number(process.env.PORT ?? 5173),
    proxy: {
      "/api": { target: gateway, changeOrigin: true },
      "/hubs": { target: gateway, changeOrigin: true, ws: true },
    },
  },
  build: {
    // The app shell (React, router, query, Radix) is ~180 kB gzipped; pages, charts, maps and SignalR load on demand.
    chunkSizeWarningLimit: 650,
    // The image's CSP (default-src 'self') refuses data: URIs, so fonts must stay files, however small.
    assetsInlineLimit: (file) => (/\.(woff2?|ttf|otf)$/.test(file) ? false : undefined),
  },
  test: {
    environment: "jsdom",
    setupFiles: ["./src/test/setup.ts"],
    css: false,
  },
});
