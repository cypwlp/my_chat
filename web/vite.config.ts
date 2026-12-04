import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

export default defineConfig({
  plugins: [react()],
  // "/" in development; the deployment sets VITE_BASE="/chat/" so the bundle can
  // live next to the forum under the same nginx server block.
  base: (globalThis as { process?: { env?: Record<string, string | undefined> } }).process?.env?.VITE_BASE ?? "/",
  server: {
    port: 5174,
    strictPort: true,
    proxy: {
      "/api": { target: "http://127.0.0.1:5210", changeOrigin: true },
      "/hubs": { target: "http://127.0.0.1:5210", changeOrigin: true, ws: true },
    },
  },
  build: {
    target: "es2021",
  },
});
