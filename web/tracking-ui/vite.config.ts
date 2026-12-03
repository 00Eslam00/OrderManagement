import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

// Everything goes through the gateway (http://localhost:5100), so the browser sees a single origin:
// no CORS, and the SignalR WebSocket is proxied like any other request.
const gateway = process.env.OMS_GATEWAY ?? "http://localhost:5100";

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      "/api": { target: gateway, changeOrigin: true },
      "/hubs": { target: gateway, changeOrigin: true, ws: true },
    },
  },
  test: {
    environment: "node",
  },
});
