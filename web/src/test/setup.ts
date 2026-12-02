import "@testing-library/jest-dom/vitest";
import { afterEach } from "vitest";
import { cleanup } from "@testing-library/react";

// Vitest runs with `globals: false`, so Testing Library's automatic cleanup hook
// is not registered and every test would see the previous test's DOM.
afterEach(cleanup);
