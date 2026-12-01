import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

export default defineConfig({
  plugins: [react()],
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
