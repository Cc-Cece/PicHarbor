export const SUPPORTED_LOCALES = ["zh-CN", "en-US", "zh-HK"];
const STORAGE_KEY = "picharbor-lang";

const cache = new Map();
const listeners = new Set();

let currentLang = "en-US";
let dict = {};

export function detectDefaultLocale() {
  try {
    const saved = localStorage.getItem(STORAGE_KEY);
    if (saved && SUPPORTED_LOCALES.includes(saved)) return saved;
  } catch (_) {}

  const nav = (navigator.language || "en-US").toLowerCase();
  if (nav.startsWith("zh-hk") || nav.startsWith("zh-tw") || nav.startsWith("zh-mo") || nav.startsWith("yue")) {
    return "zh-HK";
  }
  if (nav.startsWith("zh")) {
    return "zh-CN";
  }
  return "en-US";
}

export function getLocale() {
  return currentLang;
}

export async function loadLocale(lang) {
  const target = SUPPORTED_LOCALES.includes(lang) ? lang : "en-US";
  if (!cache.has(target)) {
    const resp = await fetch(`/locales/${target}.json`, { credentials: "same-origin" });
    if (!resp.ok) throw new Error(`Failed to load locale ${target}`);
    cache.set(target, await resp.json());
  }

  currentLang = target;
  dict = cache.get(target);
  document.documentElement.lang = target;
  try {
    localStorage.setItem(STORAGE_KEY, target);
  } catch (_) {}

  applyDom();
  for (const fn of listeners) fn(target);
  return target;
}

export function onLocaleChange(fn) {
  listeners.add(fn);
  return () => listeners.delete(fn);
}

export function t(key, ...args) {
  let val = dict[key];
  if (val === undefined) val = key;
  if (args.length > 0 && typeof val === "string") {
    val = val.replace(/\{(\d+)(?::([^}]+))?\}/g, (_, i, fmt) => {
      const raw = args[Number(i)];
      if (raw === undefined || raw === null) return "";
      if (fmt && typeof raw === "number") {
        if (/^N(\d+)$/i.test(fmt)) {
          const d = Number(fmt.slice(1));
          return raw.toLocaleString(currentLang, { minimumFractionDigits: d, maximumFractionDigits: d });
        }
        if (/^F(\d+)$/i.test(fmt)) {
          return raw.toFixed(Number(fmt.slice(1)));
        }
      }
      return String(raw);
    });
  }
  return val;
}

export function tError(code) {
  const errors = dict.errors || {};
  return errors[code] || errors.UNKNOWN || code || "Error";
}

export function applyDom(root = document) {
  root.querySelectorAll("[data-i18n]").forEach((el) => {
    el.textContent = t(el.getAttribute("data-i18n"));
  });
  root.querySelectorAll("[data-i18n-placeholder]").forEach((el) => {
    el.setAttribute("placeholder", t(el.getAttribute("data-i18n-placeholder")));
  });
  root.querySelectorAll("[data-i18n-title]").forEach((el) => {
    el.setAttribute("title", t(el.getAttribute("data-i18n-title")));
  });
}
