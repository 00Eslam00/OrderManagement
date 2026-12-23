import { useSyncExternalStore } from "react";

export type ThemePreference = "light" | "dark" | "system";

const KEY = "oms.theme";
const listeners = new Set<() => void>();
const media = window.matchMedia("(prefers-color-scheme: dark)");

function read(): ThemePreference {
  try {
    const value = localStorage.getItem(KEY);
    return value === "light" || value === "dark" ? value : "system";
  } catch {
    return "system";
  }
}

let preference = read();

function apply() {
  const dark = preference === "dark" || (preference === "system" && media.matches);
  document.documentElement.classList.toggle("dark", dark);
}

media.addEventListener("change", () => {
  apply();
  listeners.forEach((listener) => listener());
});

export function setTheme(next: ThemePreference) {
  preference = next;
  try {
    if (next === "system") localStorage.removeItem(KEY);
    else localStorage.setItem(KEY, next);
  } catch {
    // ignore
  }
  apply();
  listeners.forEach((listener) => listener());
}

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => void listeners.delete(listener);
};

export function useTheme() {
  const value = useSyncExternalStore(subscribe, () => preference);
  const resolved: "light" | "dark" = value === "system" ? (media.matches ? "dark" : "light") : value;
  return { preference: value, resolved, setTheme };
}
