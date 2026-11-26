import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import AppRoot from "./App";
import "./dealio-motion.css";
import "./lib/expressive-motion";

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <AppRoot />
  </StrictMode>,
);
